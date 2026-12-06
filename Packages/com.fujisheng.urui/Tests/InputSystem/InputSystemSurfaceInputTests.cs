using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using URUI.Animation;
using URUI.Controls;
using URUI.Documents;
using URUI.Events;
using URUI.Hosting;
using URUI.Resources;
using InputTouchPhase = UnityEngine.InputSystem.TouchPhase;
using UnityInputSystem = UnityEngine.InputSystem.InputSystem;

namespace URUI.InputSystem.Tests
{
    public sealed class InputSystemSurfaceInputTests : InputTestFixture
    {
        sealed class Clock : IUIClock
        {
            public double Now { get; set; } = 1;
            public float Delta => 0.016f;
        }

        GameObject root;
        GameObject camera;
        Surface surface;
        Document document;
        Clock clock;
        static object allocationProbe;

        public override void Setup()
        {
            base.Setup();
            camera = new GameObject("InputSystem test camera", typeof(Camera));
            camera.tag = "MainCamera";
            root = new GameObject("InputSystem test host");
            surface = root.AddComponent<Surface>();
            surface.Input.IgnoreApplicationFocusForTests = true;
            surface.Input.EnableVirtualKeyboard = false;
            surface.Input.UseUnityInput = true;
            surface.Input.InputBackend = UnityInputBackend.Auto;
            clock = new Clock();
            surface.UIClock = clock;
            document = root.AddComponent<Document>();
            document.Surface = surface;
            document.TextResources = new[]
            {
                new TextResource("/urui/controls.css", UnityEngine.Resources.Load<TextAsset>("URUI/controls"))
            };
        }

        public override void TearDown()
        {
            try
            {
                if (root != null)
                {
                    UnityEngine.Object.DestroyImmediate(root);
                }

                if (camera != null)
                {
                    UnityEngine.Object.DestroyImmediate(camera);
                }
            }
            finally
            {
                allocationProbe = null;
                base.TearDown();
            }
        }

        void Load(string body)
        {
            document.LoadHtml(
                "<!doctype html><html><head><link rel='stylesheet' href='/urui/controls.css'><style>body{margin:0;}</style></head><body>" +
                body + "</body></html>",
                "/input-system-tests.html");
            Tick();
        }

        void Tick()
        {
            clock.Now += 0.2;
            document.SynchronizeLayout();
            clock.Now += 0.2;
            document.SynchronizeLayout();
        }

        Vector2 DocToScreen(Vector2 docPos)
        {
            Assert.That(Screen.width, Is.GreaterThan(0));
            Assert.That(Screen.height, Is.GreaterThan(0));
            Assert.That(surface.Width, Is.GreaterThan(0));
            Assert.That(surface.Height, Is.GreaterThan(0));
            return new Vector2(
                docPos.x * Screen.width / surface.Width,
                (surface.Height - 1f - docPos.y) * Screen.height / surface.Height);
        }

        void PumpInput()
        {
            UnityInputSystem.Update();
            surface.Input.PollUnity();
        }

        static long Allocations(Action action)
        {
            using var recorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC.Alloc", 8192,
                ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
            action();
            recorder.Stop();
            var valid = recorder.Valid;
            var wrapped = recorder.WrappedAround;
            long count = 0;
            for (var i = 0; i < recorder.Count; ++i)
            {
                count += recorder.GetSample(i).Count;
            }

            Assert.That(valid, Is.True, "GC.Alloc采样器不可用，不能把零值当作无分配。");
            Assert.That(wrapped, Is.False, "采样容量不足。");
            return count;
        }

        static void ValidateRecorder()
        {
            Assert.That(Allocations(() => { }), Is.Zero);
            Assert.That(Allocations(() =>
            {
                allocationProbe = new byte[4096];
                GC.KeepAlive(allocationProbe);
            }), Is.GreaterThan(0), "阳性探针未被GC.Alloc捕获。");
        }

        [Test]
        public void AutoBackendSelectsInputSystemAndDispatchesMouseHoverClickAndNormalizedScroll()
        {
            Assert.That(SurfaceInput.IsInputSystemAvailable, Is.True);

            Load("<div id='box' style='position:absolute;left:40px;top:40px;width:160px;height:120px;'>Box</div>");
            var box = document.Q("box");
            var docCenter = box.WorldBound.center;
            var screenCenter = DocToScreen(docCenter);

            var downs = new List<int>();
            var ups = new List<int>();
            var wheels = new List<Vector2>();
            using var dSub = box.RegisterCallback<PointerDownEvent>(evt => downs.Add(evt.Button));
            using var uSub = box.RegisterCallback<PointerUpEvent>(evt => ups.Add(evt.Button));
            using var wSub = box.RegisterCallback<WheelEvent>(evt => wheels.Add(evt.Delta));

            var mouse = UnityInputSystem.AddDevice<Mouse>();
            // 首帧空闲轮询会激活 InputSystem ButtonControl 的同帧按放追踪标记，符合实际运行时帧流转。
            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = screenCenter });
            PumpInput();

            // Same-frame press + release on left button at box center.
            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = screenCenter }.WithButton(MouseButton.Left, true));
            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = screenCenter }.WithButton(MouseButton.Left, false));
            PumpInput();

            Assert.That(downs, Is.EqualTo(new[] { 0 }));
            Assert.That(ups, Is.EqualTo(new[] { 0 }));

            // Right and middle clicks.
            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = screenCenter }.WithButton(MouseButton.Right, true));
            PumpInput();
            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = screenCenter }.WithButton(MouseButton.Right, false));
            PumpInput();

            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = screenCenter }.WithButton(MouseButton.Middle, true));
            PumpInput();
            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = screenCenter }.WithButton(MouseButton.Middle, false));
            PumpInput();

            Assert.That(downs, Is.EqualTo(new[] { 0, 1, 2 }));
            Assert.That(ups, Is.EqualTo(new[] { 0, 1, 2 }));

            var originalBehavior = UnityInputSystem.settings.scrollDeltaBehavior;
            try
            {
                UnityInputSystem.settings.scrollDeltaBehavior = InputSettings.ScrollDeltaBehavior.UniformAcrossAllPlatforms;
                UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = screenCenter, scroll = new Vector2(0f, 1f) });
                PumpInput();

                UnityInputSystem.settings.scrollDeltaBehavior = InputSettings.ScrollDeltaBehavior.KeepPlatformSpecificInputRange;
                UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = screenCenter, scroll = new Vector2(0f, 1f) });
                PumpInput();
            }
            finally
            {
                UnityInputSystem.settings.scrollDeltaBehavior = originalBehavior;
            }

            Assert.That(wheels.Count, Is.EqualTo(2));
            Assert.That(wheels[0].y, Is.EqualTo(-1f).Within(0.01f));
            Assert.That(wheels[1].y, Is.EqualTo(-1f).Within(0.01f));

            Assert.That(
                InputSystemKeyMap.NormalizeScrollDelta(new Vector2(0f, 120f), InputSettings.ScrollDeltaBehavior.KeepPlatformSpecificInputRange, platformUses120Tick: true),
                Is.EqualTo(new Vector2(0f, 1f)));
            Assert.That(
                InputSystemKeyMap.NormalizeScrollDelta(new Vector2(0f, 1f), InputSettings.ScrollDeltaBehavior.KeepPlatformSpecificInputRange, platformUses120Tick: false),
                Is.EqualTo(new Vector2(0f, 1f)));
            Assert.That(
                InputSystemKeyMap.NormalizeScrollDelta(new Vector2(0f, 1f), InputSettings.ScrollDeltaBehavior.UniformAcrossAllPlatforms, platformUses120Tick: true),
                Is.EqualTo(new Vector2(0f, 1f)));
        }

        [Test]
        public void TouchscreenMultiTouchSameFrameTapCancelAndMouseSuppression()
        {
            Load(
                "<div id='t1' style='position:absolute;left:20px;top:20px;width:120px;height:100px;'>T1</div>" +
                "<div id='t2' style='position:absolute;left:180px;top:20px;width:120px;height:100px;'>T2</div>" +
                "<div id='m' style='position:absolute;left:20px;top:160px;width:120px;height:100px;'>Mouse</div>");

            var t1 = document.Q("t1");
            var t2 = document.Q("t2");
            var m = document.Q("m");
            var t1Screen = DocToScreen(t1.WorldBound.center);
            var t2Screen = DocToScreen(t2.WorldBound.center);
            var mScreen = DocToScreen(m.WorldBound.center);

            var t1Down = 0;
            var t1Move = 0;
            var t1Up = 0;
            var t1Cancel = 0;
            var t2Down = 0;
            var t2Up = 0;
            var mouseDown = 0;

            using var s1 = t1.RegisterCallback<PointerDownEvent>(evt => { if (evt.IsTouch) t1Down++; });
            using var s2 = t1.RegisterCallback<PointerMoveEvent>(evt => { if (evt.IsTouch) t1Move++; });
            using var s3 = t1.RegisterCallback<PointerUpEvent>(evt => { if (evt.IsTouch) t1Up++; });
            using var s4 = t1.RegisterCallback<PointerCancelEvent>(evt => { if (evt.IsTouch) t1Cancel++; });
            using var s5 = t2.RegisterCallback<PointerDownEvent>(evt => { if (evt.IsTouch) t2Down++; });
            using var s6 = t2.RegisterCallback<PointerUpEvent>(evt => { if (evt.IsTouch) t2Up++; });
            using var s7 = m.RegisterCallback<PointerDownEvent>(evt => { if (!evt.IsTouch) mouseDown++; });

            var touchscreen = UnityInputSystem.AddDevice<Touchscreen>();
            var mouse = UnityInputSystem.AddDevice<Mouse>();

            // Touch + Mouse same frame: Touch wins and Mouse is suppressed.
            BeginTouch(1, t1Screen, queueEventOnly: true, screen: touchscreen);
            BeginTouch(2, t2Screen, queueEventOnly: true, screen: touchscreen);
            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = mScreen }.WithButton(MouseButton.Left, true));
            PumpInput();

            Assert.That(t1Down, Is.EqualTo(1));
            Assert.That(t2Down, Is.EqualTo(1));
            Assert.That(mouseDown, Is.Zero);

            MoveTouch(1, t1Screen + new Vector2(8f, 0f), queueEventOnly: true, screen: touchscreen);
            EndTouch(2, t2Screen, queueEventOnly: true, screen: touchscreen);
            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = mScreen }.WithButton(MouseButton.Left, false));
            PumpInput();

            Assert.That(t1Move, Is.GreaterThanOrEqualTo(1));
            Assert.That(t2Up, Is.EqualTo(1));

            // Vanished touch slot resets to TouchPhase.None -> missing-touch Cancel fires.
            UnityInputSystem.QueueStateEvent(touchscreen, new TouchState { touchId = 1, position = t1Screen, phase = InputTouchPhase.None });
            PumpInput();
            Assert.That(t1Cancel, Is.EqualTo(1));

            // Same-frame tap on finger 3.
            BeginTouch(3, t2Screen, queueEventOnly: true, screen: touchscreen);
            EndTouch(3, t2Screen, queueEventOnly: true, screen: touchscreen);
            PumpInput();
            Assert.That(t2Down, Is.EqualTo(2));
            Assert.That(t2Up, Is.EqualTo(2));

            // Frame after touch ends (touch slot still reports Ended with !wasPressed): mouse must resume cleanly.
            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = mScreen }.WithButton(MouseButton.Left, true));
            PumpInput();
            Assert.That(mouseDown, Is.EqualTo(1));
        }

        [Test]
        public void PenTipBarrelAndMouseSuppression()
        {
            Load(
                "<div id='target' style='position:absolute;left:40px;top:40px;width:160px;height:120px;'>PenTarget</div>" +
                "<div id='m' style='position:absolute;left:240px;top:40px;width:120px;height:120px;'>MouseTarget</div>");

            var target = document.Q("target");
            var m = document.Q("m");
            var penScreen = DocToScreen(target.WorldBound.center);
            var mouseScreen = DocToScreen(m.WorldBound.center);

            var targetDownButtons = new List<int>();
            var targetCancels = 0;
            var mouseDowns = 0;

            using var s1 = target.RegisterCallback<PointerDownEvent>(evt => targetDownButtons.Add(evt.Button));
            using var s2 = target.RegisterCallback<PointerCancelEvent>(_ => targetCancels++);
            using var s3 = m.RegisterCallback<PointerDownEvent>(_ => mouseDowns++);

            var pen = UnityInputSystem.AddDevice<Pen>();
            var mouse = UnityInputSystem.AddDevice<Mouse>();

            // Pen inRange + tip press suppresses Mouse.
            UnityInputSystem.QueueStateEvent(pen, new PenState { position = penScreen }.WithButton(PenButton.InRange, true).WithButton(PenButton.Tip, true));
            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = mouseScreen }.WithButton(MouseButton.Left, true));
            PumpInput();

            Assert.That(targetDownButtons, Is.EqualTo(new[] { 0 }));
            Assert.That(mouseDowns, Is.Zero);

            // Barrel button triggers secondary button (index 1).
            UnityInputSystem.QueueStateEvent(pen, new PenState { position = penScreen }.WithButton(PenButton.InRange, true).WithButton(PenButton.Tip, false).WithButton(PenButton.BarrelFirst, true));
            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = mouseScreen }.WithButton(MouseButton.Left, false));
            PumpInput();
            Assert.That(targetDownButtons, Is.EqualTo(new[] { 0, 1 }));

            // Release barrel while in range, then start active Tip stroke interrupted by pen leaving range.
            UnityInputSystem.QueueStateEvent(pen, new PenState { position = penScreen }.WithButton(PenButton.InRange, true));
            PumpInput();
            UnityInputSystem.QueueStateEvent(pen, new PenState { position = penScreen }.WithButton(PenButton.InRange, true).WithButton(PenButton.Tip, true));
            PumpInput();
            UnityInputSystem.QueueStateEvent(pen, new PenState { position = penScreen });
            PumpInput();
            Assert.That(targetCancels, Is.EqualTo(1));

            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = mouseScreen }.WithButton(MouseButton.Left, true));
            PumpInput();
            Assert.That(mouseDowns, Is.EqualTo(1));
        }

        [UnityTest]
        public IEnumerator KeyboardMappingModifiersTabRepeatAndHotSwap()
        {
            Load(
                "<button id='first' style='position:absolute;left:20px;top:20px;width:100px;height:40px;'>First</button>" +
                "<button id='second' style='position:absolute;left:20px;top:80px;width:100px;height:40px;'>Second</button>");

            var first = document.Q<Button>("first");
            var second = document.Q<Button>("second");
            first.Focus();

            var downs = new List<(KeyCode key, InputModifiers modifiers)>();
            var ups = new List<KeyCode>();
            using var kDown = document.DocumentElement.RegisterCallback<KeyDownEvent>(evt => downs.Add((evt.KeyCode, evt.Modifiers)), TrickleDown.TrickleDown);
            using var kUp = document.DocumentElement.RegisterCallback<KeyUpEvent>(evt => ups.Add(evt.KeyCode), TrickleDown.TrickleDown);

            var keyboard = UnityInputSystem.AddDevice<Keyboard>();

            // Shift + K
            Set(keyboard.leftShiftKey, 1f, queueEventOnly: true);
            Set(keyboard.kKey, 1f, queueEventOnly: true);
            PumpInput();
            Assert.That(downs, Has.Member((KeyCode.K, InputModifiers.Shift)));

            Set(keyboard.kKey, 0f, queueEventOnly: true);
            Set(keyboard.leftShiftKey, 0f, queueEventOnly: true);
            PumpInput();
            Assert.That(ups, Has.Member(KeyCode.K));

            // Tab advances focus from first -> second
            Set(keyboard.tabKey, 1f);
            PumpInput();
            Assert.AreSame(second, document.FocusedElement);
            Set(keyboard.tabKey, 0f);
            PumpInput();

            // Key repeat on A after 0.4s
            downs.Clear();
            Set(keyboard.aKey, 1f);
            PumpInput();
            Assert.That(downs.FindAll(entry => entry.key == KeyCode.A).Count, Is.EqualTo(1));

            var startTime = Time.unscaledTime;
            var realDeadline = Time.realtimeSinceStartup + 2.0f;
            while (Time.realtimeSinceStartup < realDeadline &&
                   (Time.unscaledTime - startTime < 0.6f || downs.FindAll(entry => entry.key == KeyCode.A).Count < 2))
            {
                yield return null;
            }

            Assert.That(downs.FindAll(entry => entry.key == KeyCode.A).Count, Is.GreaterThanOrEqualTo(2));

            // Hot-swap removes old keyboard cleanly (synthesizes KeyUp for held A) and rebinds new keyboard.
            UnityInputSystem.RemoveDevice(keyboard);
            PumpInput();
            Assert.That(ups, Has.Member(KeyCode.A));

            var newKeyboard = UnityInputSystem.AddDevice<Keyboard>();
            Set(newKeyboard.zKey, 1f);
            PumpInput();
            Assert.That(downs.Exists(entry => entry.key == KeyCode.Z), Is.True);
        }

        [Test]
        public unsafe void KeyboardTextSurrogatesImeLifecycleAndDeviceCommands()
        {
            Load(
                "<input id='field' type='text' value='' style='position:absolute;left:32px;top:48px;width:180px;height:36px;'>" +
                "<input id='ro' type='text' value='locked' readonly style='position:absolute;left:32px;top:100px;width:180px;height:36px;'>");

            var field = document.Q<TextField>("field");
            var ro = document.Q<TextField>("ro");
            var keyboard = UnityInputSystem.AddDevice<Keyboard>();

            var imeStates = new List<bool>();
            var imeCursorPositions = new List<Vector2>();
            InputDeviceCommandDelegate commandSpy = (device, cmd) =>
            {
                if (cmd->type == EnableIMECompositionCommand.Type)
                {
                    imeStates.Add(((EnableIMECompositionCommand*)cmd)->imeEnabled);
                }
                else if (cmd->type == SetIMECursorPositionCommand.Type)
                {
                    imeCursorPositions.Add(((SetIMECursorPositionCommand*)cmd)->position);
                }

                return null;
            };

            UnityInputSystem.onDeviceCommand += commandSpy;
            try
            {
                // ReadOnly field must NOT enable IME.
                Assert.That(ro.Focus(), Is.True);
                PumpInput();
                Assert.That(imeStates, Has.No.Member(true));

                // Editable field enables IME and sets upper-left cursor position.
                Assert.That(field.Focus(), Is.True);
                PumpInput();
                Assert.That(imeStates, Has.Member(true));
                var expectedCursor = new Vector2(
                    field.WorldBound.x * Screen.width / surface.Width,
                    field.WorldBound.yMax * Screen.height / surface.Height);
                Assert.That(imeCursorPositions, Is.Not.Empty);
                var lastCursor = imeCursorPositions[imeCursorPositions.Count - 1];
                Assert.That(lastCursor.x, Is.EqualTo(expectedCursor.x).Within(0.5f));
                Assert.That(lastCursor.y, Is.EqualTo(expectedCursor.y).Within(0.5f));

                // Text events with control char filtering + CJK + UTF-16 surrogate pair Emoji.
                UnityInputSystem.QueueTextEvent(keyboard, '\b');
                UnityInputSystem.QueueTextEvent(keyboard, '\r');
                UnityInputSystem.QueueTextEvent(keyboard, '\n');
                foreach (var ch in "中😀A")
                {
                    UnityInputSystem.QueueTextEvent(keyboard, ch);
                }
                PumpInput();
                Assert.That(field.Value, Is.EqualTo("中😀A"));

                // IME preview -> same-frame commit.
                var compEvt = IMECompositionEvent.Create(keyboard.deviceId, "nihao", currentTime);
                UnityInputSystem.QueueEvent(ref compEvt);
                PumpInput();
                Assert.That(surface.Input.HasActiveComposition, Is.True);
                Assert.That(field.Value, Is.EqualTo("中😀A"));

                var commitComp = IMECompositionEvent.Create(keyboard.deviceId, "", currentTime);
                UnityInputSystem.QueueEvent(ref commitComp);
                foreach (var ch in "你好")
                {
                    UnityInputSystem.QueueTextEvent(keyboard, ch);
                }
                PumpInput();
                Assert.That(surface.Input.HasActiveComposition, Is.False);
                Assert.That(field.Value, Is.EqualTo("中😀A你好"));

                // Split-frame IME commit: QueueTextEvent on frame 1 while IME string clears on frame 2.
                var compEvt2 = IMECompositionEvent.Create(keyboard.deviceId, "ci", currentTime);
                UnityInputSystem.QueueEvent(ref compEvt2);
                PumpInput();
                Assert.That(surface.Input.HasActiveComposition, Is.True);

                UnityInputSystem.QueueTextEvent(keyboard, '词');
                PumpInput();
                Assert.That(surface.Input.HasActiveComposition, Is.False);
                Assert.That(field.Value, Is.EqualTo("中😀A你好词"));

                var delayedClear = IMECompositionEvent.Create(keyboard.deviceId, "", currentTime);
                UnityInputSystem.QueueEvent(ref delayedClear);
                PumpInput();
                Assert.That(field.Value, Is.EqualTo("中😀A你好词"));

                // IME cancel without commit.
                var compEvt3 = IMECompositionEvent.Create(keyboard.deviceId, "temp", currentTime);
                UnityInputSystem.QueueEvent(ref compEvt3);
                PumpInput();
                Assert.That(surface.Input.HasActiveComposition, Is.True);

                var cancelComp = IMECompositionEvent.Create(keyboard.deviceId, "", currentTime);
                UnityInputSystem.QueueEvent(ref cancelComp);
                PumpInput();
                Assert.That(surface.Input.HasActiveComposition, Is.False);
                Assert.That(field.Value, Is.EqualTo("中😀A你好词"));

                // Disabling surface disables IME cleanly.
                surface.enabled = false;
                Assert.That(imeStates[imeStates.Count - 1], Is.False);
            }
            finally
            {
                UnityInputSystem.onDeviceCommand -= commandSpy;
            }
        }

        [UnityTest]
        public IEnumerator InputActionSourceGamepadNavigationSubmitCancelAndTextCooperation()
        {
            Load(
                "<button id='b0' style='position:absolute;left:20px;top:20px;width:90px;height:36px;'>B0</button>" +
                "<button id='b1' style='position:absolute;left:150px;top:20px;width:90px;height:36px;'>B1</button>" +
                "<button id='b2' style='position:absolute;left:280px;top:20px;width:90px;height:36px;'>B2</button>" +
                "<input id='slider' type='range' min='0' max='10' step='2' value='4' style='position:absolute;left:20px;top:90px;width:160px;height:30px;'>" +
                "<input id='field' type='text' value='hi' style='position:absolute;left:20px;top:150px;width:180px;height:36px;'>");

            var b0 = document.Q<Button>("b0");
            var b1 = document.Q<Button>("b1");
            var b2 = document.Q<Button>("b2");
            var slider = document.Q<Slider>("slider");
            var field = document.Q<TextField>("field");

            var map = CreateUiActionMap();
            using var actionSource = new InputActionSurfaceInputSource(map, ownsActionMapEnable: true)
            {
                NavigateRepeatDelay = 0.05f,
                NavigateRepeatInterval = 0.03f
            };
            surface.Input.InputSource = actionSource;

            var gamepad = UnityInputSystem.AddDevice<Gamepad>();
            var keyboard = UnityInputSystem.AddDevice<Keyboard>();

            var b0Clicks = 0;
            b0.Clicked += () => b0Clicks++;
            b0.Focus();

            // Space bound to Submit must activate button ONCE without duplicate KeyDown(Space).
            Set(keyboard.spaceKey, 1f);
            PumpInput();
            Set(keyboard.spaceKey, 0f);
            PumpInput();
            Assert.That(b0Clicks, Is.EqualTo(1));

            // Gamepad D-pad Right hold repeat moves b0 -> b1 -> b2.
            Set(gamepad.dpad.right, 1f);
            PumpInput();
            Assert.AreSame(b1, document.FocusedElement);

            var startTime = Time.unscaledTime;
            var maxFrames = 200;
            while (maxFrames-- > 0 && !ReferenceEquals(document.FocusedElement, b2) && Time.unscaledTime - startTime < 0.5f)
            {
                yield return null;
            }
            Assert.AreSame(b2, document.FocusedElement);

            Set(gamepad.dpad.right, 0f);
            PumpInput();

            // Slider consumes Navigate Right rather than moving focus.
            slider.Focus();
            Set(gamepad.dpad.right, 1f);
            PumpInput();
            Set(gamepad.dpad.right, 0f);
            PumpInput();
            Assert.AreSame(slider, document.FocusedElement);
            Assert.That(slider.Value, Is.EqualTo(6f).Within(0.001f));

            // TextField cooperation: Keyboard W/A/S/D/Space must type instead of Navigating/Submitting away,
            // while Gamepad D-pad still navigates and Keyboard Escape cancels IME / dispatches Escape.
            var escaped = false;
            using var escSub = field.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.KeyCode == KeyCode.Escape)
                {
                    escaped = true;
                }
            });

            field.Focus();
            PumpInput();
            Set(keyboard.dKey, 1f);
            UnityInputSystem.QueueTextEvent(keyboard, 'd');
            PumpInput();
            Set(keyboard.dKey, 0f);
            PumpInput();

            Set(keyboard.spaceKey, 1f);
            UnityInputSystem.QueueTextEvent(keyboard, ' ');
            PumpInput();
            Set(keyboard.spaceKey, 0f);
            PumpInput();

            Assert.AreSame(field, document.FocusedElement);
            Assert.That(field.Value, Is.EqualTo("d hi"));

            Set(gamepad.buttonEast, 1f);
            PumpInput();
            Set(gamepad.buttonEast, 0f);
            PumpInput();
            Assert.That(escaped, Is.True);

            Set(gamepad.dpad.up, 1f);
            PumpInput();
            Set(gamepad.dpad.up, 0f);
            PumpInput();
            Assert.AreSame(slider, document.FocusedElement);
        }

        [Test]
        public void LifecycleDisableUseUnityInputFalseAndDestroyUnsubscribeCleanly()
        {
            Load("<input id='field' type='text' value='ok' style='position:absolute;left:20px;top:20px;width:160px;height:36px;'>");
            var field = document.Q<TextField>("field");
            var keyboard = UnityInputSystem.AddDevice<Keyboard>();

            field.Focus();
            PumpInput();

            surface.Input.UseUnityInput = false;
            UnityInputSystem.QueueTextEvent(keyboard, 'X');
            PumpInput();
            Assert.That(field.Value, Is.EqualTo("ok"));

            surface.Input.UseUnityInput = true;
            PumpInput();
            UnityInputSystem.QueueTextEvent(keyboard, 'Y');
            PumpInput();
            Assert.That(field.Value, Is.EqualTo("Yok"));

            surface.enabled = false;
            UnityInputSystem.QueueTextEvent(keyboard, 'Z');
            UnityInputSystem.Update();

            UnityEngine.Object.DestroyImmediate(root);
            root = null;
            surface = null;

            Assert.DoesNotThrow(() =>
            {
                UnityInputSystem.QueueTextEvent(keyboard, 'W');
                UnityInputSystem.Update();
            });
        }

        [Test]
        public void IdleAndSteadyMouseInputSystemPollingAllocatesZeroBytes()
        {
            ValidateRecorder();

            Load("<div id='box' style='position:absolute;left:20px;top:20px;width:120px;height:80px;'>Idle</div>");
            var mouse = UnityInputSystem.AddDevice<Mouse>();
            UnityInputSystem.AddDevice<Keyboard>();
            var emptyScreen = DocToScreen(new Vector2(300f, 300f));

            UnityInputSystem.QueueStateEvent(mouse, new MouseState { position = emptyScreen });
            PumpInput();
            PumpInput();

            Assert.That(Allocations(() =>
            {
                for (var i = 0; i < 64; i++)
                {
                    surface.Input.PollUnity();
                }
            }), Is.Zero);

            var map = CreateUiActionMap();
            using var actionSource = new InputActionSurfaceInputSource(map, ownsActionMapEnable: true);
            surface.Input.InputSource = actionSource;

            PumpInput();
            PumpInput();

            Assert.That(Allocations(() =>
            {
                for (var i = 0; i < 64; i++)
                {
                    surface.Input.PollUnity();
                }
            }), Is.Zero);
        }

        static InputActionMap CreateUiActionMap()
        {
            var map = new InputActionMap("UI");
            map.AddAction("Point", InputActionType.PassThrough, "<Mouse>/position");
            map.AddAction("Click", InputActionType.PassThrough, "<Mouse>/leftButton");
            map.AddAction("RightClick", InputActionType.PassThrough, "<Mouse>/rightButton");
            map.AddAction("ScrollWheel", InputActionType.PassThrough, "<Mouse>/scroll");

            var navigate = map.AddAction("Navigate", InputActionType.PassThrough);
            navigate.AddBinding("<Gamepad>/dpad");
            navigate.AddBinding("<Gamepad>/leftStick");
            navigate.AddCompositeBinding("2DVector")
                .With("Up", "<Keyboard>/w")
                .With("Down", "<Keyboard>/s")
                .With("Left", "<Keyboard>/a")
                .With("Right", "<Keyboard>/d");

            var submit = map.AddAction("Submit", InputActionType.Button);
            submit.AddBinding("<Gamepad>/buttonSouth");
            submit.AddBinding("<Keyboard>/enter");
            submit.AddBinding("<Keyboard>/space");

            var cancel = map.AddAction("Cancel", InputActionType.Button);
            cancel.AddBinding("<Gamepad>/buttonEast");
            cancel.AddBinding("<Keyboard>/escape");

            return map;
        }
    }
}
