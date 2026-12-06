using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Profiling;
using UnityEngine;
using URUI.Animation;
using URUI.Controls;
using URUI.Documents;
using URUI.Events;
using URUI.Hosting;
using URUI.Resources;

namespace URUI.Tests
{
    public sealed class SurfaceInputNavigationAndVirtualKeyboardTests
    {
        sealed class Clock : IUIClock
        {
            public double Now { get; set; } = 1;
            public float Delta => 0f;
        }

        sealed class NoopInputSource : ISurfaceInputSource
        {
            public int PollCount;
            public int ResetCount;
            public int DisposeCount;

            public void Poll(SurfaceInput input) => PollCount++;
            public void OnReset() => ResetCount++;
            public void Dispose() => DisposeCount++;
        }

        sealed class FakeVirtualKeyboardHost : IVirtualKeyboardHost
        {
            public bool IsSupported { get; set; } = true;
            public int OpenCount { get; private set; }
            public VirtualKeyboardRequest LastRequest { get; private set; }
            public FakeVirtualKeyboardSession CurrentSession { get; private set; }

            public IVirtualKeyboardSession Open(in VirtualKeyboardRequest request)
            {
                OpenCount++;
                LastRequest = request;
                CurrentSession = new FakeVirtualKeyboardSession(request.Text);
                return CurrentSession;
            }
        }

        sealed class FakeVirtualKeyboardSession : IVirtualKeyboardSession
        {
            public FakeVirtualKeyboardSession(string initialText)
            {
                Text = initialText ?? "";
            }

            public string Text { get; set; }
            public TouchScreenKeyboard.Status Status { get; set; } = TouchScreenKeyboard.Status.Visible;
            public bool Active { get; set; } = true;
            public bool Closed { get; private set; }
            public bool Disposed { get; private set; }

            public void Close()
            {
                Closed = true;
                Active = false;
            }

            public void Dispose()
            {
                Disposed = true;
            }
        }

        GameObject root;
        GameObject camera;
        Surface surface;
        Document document;
        Clock clock;
        static object allocationProbe;

        [SetUp]
        public void SetUp()
        {
            camera = new GameObject("Surface input camera", typeof(Camera));
            camera.tag = "MainCamera";
            root = new GameObject("Surface input host");
            surface = root.AddComponent<Surface>();
            surface.Input.UseUnityInput = false;
            surface.Input.IgnoreApplicationFocusForTests = true;
            clock = new Clock();
            surface.UIClock = clock;
            document = root.AddComponent<Document>();
            document.Surface = surface;
            document.TextResources = new[]
            {
                new TextResource("/urui/controls.css", UnityEngine.Resources.Load<TextAsset>("URUI/controls"))
            };
        }

        [TearDown]
        public void TearDown()
        {
            if (surface != null)
            {
                surface.Input.SetVirtualKeyboardHostForTests(null);
            }

            UnityEngine.Object.DestroyImmediate(root);
            UnityEngine.Object.DestroyImmediate(camera);
            allocationProbe = null;
        }

        void Load(string body)
        {
            document.LoadHtml(
                "<!doctype html><html><head><link rel='stylesheet' href='/urui/controls.css'><style>body{margin:0;}</style></head><body>" +
                body + "</body></html>",
                "/surface-input-tests.html");
            Tick();
        }

        void Tick()
        {
            clock.Now += 0.2;
            document.SynchronizeLayout();
            clock.Now += 0.2;
            document.SynchronizeLayout();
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
        public void SpatialNavigationMovesFocusByGeometryAndRespectsControlKeyConsumption()
        {
            Load(
                "<button id='b00' style='position:absolute;left:20px;top:20px;width:80px;height:40px;'>B00</button>" +
                "<button id='disabled' disabled style='position:absolute;left:105px;top:20px;width:30px;height:40px;'>Dis</button>" +
                "<button id='b01' style='position:absolute;left:150px;top:20px;width:80px;height:40px;'>B01</button>" +
                "<button id='excluded' tabindex='-1' style='position:absolute;left:20px;top:65px;width:80px;height:20px;'>Ex</button>" +
                "<button id='b10' style='position:absolute;left:20px;top:100px;width:80px;height:40px;'>B10</button>" +
                "<button id='b11' style='position:absolute;left:150px;top:100px;width:80px;height:40px;'>B11</button>" +
                "<input id='slider' type='range' min='0' max='10' step='2' value='4' style='position:absolute;left:20px;top:170px;width:160px;height:30px;'>" +
                "<div id='hbar' tabindex='0' style='position:absolute;left:20px;top:215px;width:160px;height:24px;'></div>");

            var b00 = document.Q<Button>("b00");
            var b01 = document.Q<Button>("b01");
            var b10 = document.Q<Button>("b10");
            var b11 = document.Q<Button>("b11");
            var slider = document.Q<Slider>("slider");
            var hbar = document.Q("hbar");
            var hbarCount = 0;
            using var hbarSub = hbar.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.KeyCode == KeyCode.LeftArrow || evt.KeyCode == KeyCode.RightArrow)
                {
                    hbarCount++;
                    evt.PreventDefault();
                }
            });

            Assert.That(b00.Focus(), Is.True);
            Assert.AreSame(b00, document.FocusedElement);

            Assert.That(surface.Input.Navigate(NavigationDirection.Right), Is.True);
            Assert.AreSame(b01, document.FocusedElement);

            Assert.That(surface.Input.Navigate(NavigationDirection.Down), Is.True);
            Assert.AreSame(b11, document.FocusedElement);

            Assert.That(surface.Input.Navigate(NavigationDirection.Left), Is.True);
            Assert.AreSame(b10, document.FocusedElement);

            Assert.That(surface.Input.Navigate(NavigationDirection.Up), Is.True);
            Assert.AreSame(b00, document.FocusedElement);

            Assert.That(surface.Input.Navigate(NavigationDirection.Next), Is.True);
            Assert.AreSame(b01, document.FocusedElement);
            Assert.That(surface.Input.Navigate(NavigationDirection.Previous), Is.True);
            Assert.AreSame(b00, document.FocusedElement);

            Assert.That(slider.Focus(), Is.True);
            Assert.That(surface.Input.Navigate(NavigationDirection.Right), Is.True);
            Assert.AreSame(slider, document.FocusedElement);
            Assert.That(slider.Value, Is.EqualTo(6f).Within(0.001f));

            Assert.That(surface.Input.Navigate(NavigationDirection.Left), Is.True);
            Assert.AreSame(slider, document.FocusedElement);
            Assert.That(slider.Value, Is.EqualTo(4f).Within(0.001f));

            // RangeField 同样响应 Up/Down 步进并调用 PreventDefault，此时需靠 Tab/Previous 离开。
            Assert.That(surface.Input.Navigate(NavigationDirection.Up), Is.True);
            Assert.AreSame(slider, document.FocusedElement);
            Assert.That(slider.Value, Is.EqualTo(6f).Within(0.001f));

            Assert.That(surface.Input.Navigate(NavigationDirection.Previous), Is.True);
            Assert.AreSame(b11, document.FocusedElement);

            // 仅消费左右方向键的控件：左右保留焦点，向上未被消费时迁移到 Slider。
            Assert.That(hbar.Focus(), Is.True);
            Assert.That(surface.Input.Navigate(NavigationDirection.Right), Is.True);
            Assert.AreSame(hbar, document.FocusedElement);
            Assert.That(hbarCount, Is.EqualTo(1));

            Assert.That(surface.Input.Navigate(NavigationDirection.Up), Is.True);
            Assert.AreSame(slider, document.FocusedElement);
        }

        [Test]
        public void SubmitAndCancelActivateFocusedControlsAndCancelComposition()
        {
            Load(
                "<button id='btn' style='position:absolute;left:20px;top:20px;width:100px;height:36px;'>Go</button>" +
                "<input id='field' type='text' value='abc' style='position:absolute;left:20px;top:80px;width:140px;height:36px;'>");

            var button = document.Q<Button>("btn");
            var field = document.Q<TextField>("field");
            var clicks = 0;
            button.Clicked += () => clicks++;

            Assert.That(document.FocusedElement, Is.Null.Or.SameAs(document.DocumentElement));
            surface.Input.Submit();
            Assert.AreSame(button, document.FocusedElement);
            Assert.That(clicks, Is.Zero);

            surface.Input.Submit();
            Assert.That(clicks, Is.EqualTo(1));

            Assert.That(field.Focus(), Is.True);
            var keys = new List<KeyCode>();
            using var sub = field.RegisterCallback<KeyDownEvent>(evt => keys.Add(evt.KeyCode));

            surface.Input.SendComposition("zhong");
            Assert.That(surface.Input.HasActiveComposition, Is.True);

            surface.Input.Cancel();
            Assert.That(surface.Input.HasActiveComposition, Is.False);
            Assert.That(field.Value, Is.EqualTo("abc"));
            Assert.That(keys, Has.No.Member(KeyCode.Escape));

            surface.Input.Cancel();
            Assert.That(keys, Has.Member(KeyCode.Escape));
        }

        [Test]
        public void VirtualKeyboardLifecycleSyncsEditsSubmitCancelReadOnlyAndKeyboardTypes()
        {
            Load(
                "<input id='plain' type='text' value='hi' maxlength='12' placeholder='name' style='position:absolute;left:10px;top:10px;width:140px;height:28px;'>" +
                "<textarea id='area' style='position:absolute;left:10px;top:45px;width:140px;height:40px;'>line1</textarea>" +
                "<input id='pwd' type='password' value='sec' style='position:absolute;left:10px;top:95px;width:140px;height:28px;'>" +
                "<input id='num' type='number' value='1.5' style='position:absolute;left:10px;top:130px;width:140px;height:28px;'>" +
                "<input id='int' type='number' data-urui-type='URUI.Controls.IntegerField' value='7' style='position:absolute;left:10px;top:165px;width:140px;height:28px;'>" +
                "<input id='email' type='email' data-urui-type='URUI.Controls.TextField' value='a@b.c' style='position:absolute;left:10px;top:200px;width:140px;height:28px;'>" +
                "<input id='url' type='url' data-urui-type='URUI.Controls.TextField' value='https://a' style='position:absolute;left:10px;top:235px;width:140px;height:28px;'>" +
                "<input id='tel' type='tel' data-urui-type='URUI.Controls.TextField' value='123' style='position:absolute;left:10px;top:270px;width:140px;height:28px;'>" +
                "<input id='ro' type='text' value='locked' readonly style='position:absolute;left:10px;top:305px;width:140px;height:28px;'>");

            var host = new FakeVirtualKeyboardHost { IsSupported = true };
            var noop = new NoopInputSource();
            surface.Input.SetVirtualKeyboardHostForTests(host);
            surface.Input.InputBackend = UnityInputBackend.Custom;
            surface.Input.InputSource = noop;
            surface.Input.UseUnityInput = true;

            var plain = document.Q<TextField>("plain");
            var area = document.Q<TextField>("area");
            var pwd = document.Q<TextField>("pwd");
            var num = document.Q<FloatField>("num");
            var integer = document.Q<IntegerField>("int");
            var email = document.Q<TextField>("email");
            var url = document.Q<TextField>("url");
            var tel = document.Q<TextField>("tel");
            var ro = document.Q<TextField>("ro");

            Assert.That(ro.Focus(), Is.True);
            surface.Input.PollUnity();
            Assert.That(host.OpenCount, Is.Zero);
            Assert.That(surface.Input.HasVirtualKeyboardSession, Is.False);

            Assert.That(area.Focus(), Is.True);
            surface.Input.PollUnity();
            Assert.That(host.LastRequest.Multiline, Is.True);
            Assert.That(host.LastRequest.KeyboardType, Is.EqualTo(TouchScreenKeyboardType.Default));

            Assert.That(pwd.Focus(), Is.True);
            surface.Input.PollUnity();
            Assert.That(host.LastRequest.Secure, Is.True);

            Assert.That(num.Focus(), Is.True);
            surface.Input.PollUnity();
            Assert.That(host.LastRequest.KeyboardType, Is.EqualTo(TouchScreenKeyboardType.NumbersAndPunctuation));

            Assert.That(integer.Focus(), Is.True);
            surface.Input.PollUnity();
            Assert.That(host.LastRequest.KeyboardType, Is.EqualTo(TouchScreenKeyboardType.NumberPad));

            Assert.That(email.Focus(), Is.True);
            surface.Input.PollUnity();
            Assert.That(host.LastRequest.KeyboardType, Is.EqualTo(TouchScreenKeyboardType.EmailAddress));

            Assert.That(url.Focus(), Is.True);
            surface.Input.PollUnity();
            Assert.That(host.LastRequest.KeyboardType, Is.EqualTo(TouchScreenKeyboardType.URL));

            Assert.That(tel.Focus(), Is.True);
            surface.Input.PollUnity();
            Assert.That(host.LastRequest.KeyboardType, Is.EqualTo(TouchScreenKeyboardType.PhonePad));

            string submittedValue = null;
            plain.Submitted += val => submittedValue = val;
            Assert.That(plain.Focus(), Is.True);
            surface.Input.PollUnity();
            Assert.That(surface.Input.HasVirtualKeyboardSession, Is.True);
            Assert.That(host.LastRequest.CharacterLimit, Is.EqualTo(12));
            Assert.That(host.LastRequest.Placeholder, Is.EqualTo("name"));

            var session = host.CurrentSession;
            session.Text = "hello";
            surface.Input.PollUnity();
            Assert.That(plain.Value, Is.EqualTo("hello"));

            session.Status = TouchScreenKeyboard.Status.Done;
            session.Active = false;
            surface.Input.PollUnity();
            Assert.That(submittedValue, Is.EqualTo("hello"));
            Assert.That(surface.Input.HasVirtualKeyboardSession, Is.False);
            Assert.That(session.Closed, Is.True);

            var openCountBeforeIdle = host.OpenCount;
            surface.Input.PollUnity();
            Assert.That(host.OpenCount, Is.EqualTo(openCountBeforeIdle));

            var tapPos = plain.WorldBound.center;
            surface.Input.SendPointer(PointerPhase.Down, tapPos, pressedButtons: 1);
            surface.Input.SendPointer(PointerPhase.Up, tapPos);
            surface.Input.PollUnity();
            Assert.That(host.OpenCount, Is.EqualTo(openCountBeforeIdle + 1));

            session = host.CurrentSession;
            session.Text = "abandoned";
            surface.Input.PollUnity();
            Assert.That(plain.Value, Is.EqualTo("abandoned"));

            session.Status = TouchScreenKeyboard.Status.Canceled;
            session.Active = false;
            surface.Input.PollUnity();
            Assert.That(plain.Value, Is.EqualTo("hello"));
            Assert.That(surface.Input.HasVirtualKeyboardSession, Is.False);

            surface.Input.SendPointer(PointerPhase.Down, tapPos, pressedButtons: 1);
            surface.Input.SendPointer(PointerPhase.Up, tapPos);
            surface.Input.PollUnity();
            session = host.CurrentSession;
            session.Text = "blur-saved";
            surface.Input.PollUnity();
            session.Status = TouchScreenKeyboard.Status.LostFocus;
            session.Active = false;
            surface.Input.PollUnity();
            Assert.That(plain.Value, Is.EqualTo("blur-saved"));

            surface.Input.SendPointer(PointerPhase.Down, tapPos, pressedButtons: 1);
            surface.Input.SendPointer(PointerPhase.Up, tapPos);
            surface.Input.PollUnity();
            Assert.That(surface.Input.HasVirtualKeyboardSession, Is.True);

            surface.Input.EnableVirtualKeyboard = false;
            Assert.That(surface.Input.HasVirtualKeyboardSession, Is.False);
        }

        [Test]
        public void InputBackendSelectionAndCustomSourcePreventDoubleDispatch()
        {
            Load("<button id='btn' style='width:80px;height:30px;'>OK</button>");

            var sourceA = new NoopInputSource();
            var sourceB = new NoopInputSource();
            surface.Input.UseUnityInput = true;
            surface.Input.InputBackend = UnityInputBackend.Auto;
            surface.Input.InputSource = sourceA;

            surface.Input.PollUnity();
            surface.Input.PollUnity();
            Assert.That(sourceA.PollCount, Is.EqualTo(2));

            surface.Input.InputBackend = UnityInputBackend.Custom;
            Assert.That(sourceA.ResetCount, Is.EqualTo(1));
            surface.Input.PollUnity();
            Assert.That(sourceA.PollCount, Is.EqualTo(3));

            surface.Input.InputSource = null;
            Assert.That(sourceA.ResetCount, Is.EqualTo(2));
            surface.Input.PollUnity();
            Assert.That(sourceA.PollCount, Is.EqualTo(3));

            surface.Input.InputSource = sourceB;
            surface.Input.PollUnity();
            Assert.That(sourceB.PollCount, Is.EqualTo(1));

            surface.Input.UseUnityInput = false;
            Assert.That(sourceB.ResetCount, Is.EqualTo(1));
            surface.Input.PollUnity();
            Assert.That(sourceB.PollCount, Is.EqualTo(1));

            surface.Input.UseUnityInput = true;
            surface.Input.PollUnity();
            Assert.That(sourceB.PollCount, Is.EqualTo(2));

            surface.enabled = false;
            Assert.That(sourceB.ResetCount, Is.EqualTo(2));

            UnityEngine.Object.DestroyImmediate(root);
            root = null;
            surface = null;
            Assert.That(sourceB.DisposeCount, Is.Zero);
        }

        [Test]
        public void SpatialNavigationAndIdleVirtualKeyboardAllocateZeroBytes()
        {
            ValidateRecorder();

            Load(
                "<button id='b00' style='position:absolute;left:20px;top:20px;width:80px;height:40px;'>B00</button>" +
                "<button id='b01' style='position:absolute;left:150px;top:20px;width:80px;height:40px;'>B01</button>" +
                "<button id='b10' style='position:absolute;left:20px;top:100px;width:80px;height:40px;'>B10</button>" +
                "<div id='consumer' tabindex='0' style='position:absolute;left:20px;top:160px;width:160px;height:30px;'></div>" +
                "<input id='field' type='text' value='abc' style='position:absolute;left:20px;top:210px;width:140px;height:30px;'>");

            var b00 = document.Q<Button>("b00");
            var consumer = document.Q("consumer");
            using var consumerSub = consumer.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.KeyCode == KeyCode.RightArrow)
                {
                    evt.PreventDefault();
                }
            });
            var field = document.Q<TextField>("field");
            var host = new FakeVirtualKeyboardHost { IsSupported = false };
            var noop = new NoopInputSource();

            surface.Input.SetVirtualKeyboardHostForTests(host);
            surface.Input.InputBackend = UnityInputBackend.Custom;
            surface.Input.InputSource = noop;
            surface.Input.UseUnityInput = true;

            Assert.That(b00.Focus(), Is.True);
            surface.Input.Navigate(NavigationDirection.Left);
            surface.Input.Navigate(NavigationDirection.Up);
            Assert.That(Allocations(() =>
            {
                for (var i = 0; i < 64; i++)
                {
                    surface.Input.Navigate(NavigationDirection.Up);
                }
            }), Is.Zero);

            Assert.That(consumer.Focus(), Is.True);
            surface.Input.Navigate(NavigationDirection.Right);
            Assert.That(Allocations(() =>
            {
                for (var i = 0; i < 64; i++)
                {
                    surface.Input.Navigate(NavigationDirection.Right);
                }
            }), Is.Zero);

            Assert.That(field.Focus(), Is.True);
            surface.Input.PollUnity();
            Assert.That(Allocations(() =>
            {
                for (var i = 0; i < 64; i++)
                {
                    surface.Input.PollUnity();
                }
            }), Is.Zero);

            host.IsSupported = true;
            surface.Input.PollUnity();
            Assert.That(surface.Input.HasVirtualKeyboardSession, Is.True);
            surface.Input.PollUnity();
            Assert.That(Allocations(() =>
            {
                for (var i = 0; i < 64; i++)
                {
                    surface.Input.PollUnity();
                }
            }), Is.Zero);
        }
    }
}
