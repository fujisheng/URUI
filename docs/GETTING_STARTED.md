# Getting Started with URUI

**English** | [中文](GETTING_STARTED_ZH.md)

Target Unity version: **`6000.3.22f1`**.

## 1. Try Tideglass Beacon Immediately (`SampleProject/`)

The quickest way to inspect URUI across all modules is the standalone URP showcase project included in this repository:

1. Launch **Unity Hub** and open `/SampleProject` using Unity **`6000.3.22f1`**.
2. Select **Tools → URUI → Open Tideglass Beacon Sample**.
3. Press **Play** for guest login, orbital module browsing, skill preview, and the trial. Press `F1` for rendering statistics.

## 2. Install URUI Packages into Your Own Project

Add local packages via **Window → Package Manager → + → Add package from disk...**:

1. Required Core runtime: `Packages/com.fujisheng.urui/package.json` (`0.8.0-preview.1`)
2. Optional visual FX / particles package: `Packages/com.fujisheng.urui.effect/package.json` (`0.5.0-preview.1`)
3. Optional Editor Workbench & Agent HTTP v1: `Packages/com.fujisheng.urui.authoring/package.json` (`0.1.0-preview.1`)

Then import the primary package sample:
- Click **Tools → URUI → Open Tideglass Beacon Sample** (automatically imports `Samples~/Tideglass Beacon` and opens `Tideglass.unity`), or import **Hello URUI** / **Element Playground** / **Runtime Controls** via Package Manager.

## 3. Minimal Hello World Scene in 30 Seconds

1. Ensure an enabled **Main Camera** exists in your scene (`Camera.main != null`).
2. Under **URP**, register a `ScriptableRendererFeature` calling `surface.SubmitRendering(cmd, target, viewport, info)` (see [URP Render Pipeline Guide](RENDER_PIPELINE_URP.md)). Under **Built-in RP**, `RenderHost` attaches automatically.
3. Attach `Surface` and `Document` (or a small controller `MonoBehaviour`) and load clean HTML + CSS:

```csharp
using UnityEngine;
using URUI.Documents;
using URUI.Hosting;
using URUI.Controls;
using URUI.Events;

public sealed class QuickGreeting : MonoBehaviour
{
    void Start()
    {
        var surface = gameObject.AddComponent<Surface>();
        var doc = gameObject.AddComponent<Document>();
        doc.Surface = surface;
        doc.LoadHtml(@"<!doctype html>
<html>
<head>
  <link rel='stylesheet' href='/urui/base.css'>
  <style>
    body { margin: 32px; background: #f6f1e7; font-family: sans-serif; }
    #btn { width: 180px; height: 40px; background: #ef5a36; color: white; border-radius: 999px; }
  </style>
</head>
<body>
  <h2 id='title'>Hello URUI!</h2>
  <button id='btn' type='button'>Tap Me</button>
</body>
</html>", "/ui/greeting.html");

        doc.Q<Button>("btn")?.RegisterCallback<ClickEvent>(_ =>
        {
            doc.Q("title").Text = "Clicked cleanly!";
        });
    }
}
```

## 4. Input Systems (New Input System, Legacy, Gamepad & Mobile TouchScreenKeyboard)

URUI works out of the box across all three Unity **Active Input Handling** settings (`Old`, `New`, and `Both`):

- **Zero-config default (`UnityInputBackend.Auto`)**: When `com.unity.inputsystem` is installed and active, `Surface.Input` automatically selects `InputSystem` (including under `Both`, preventing duplicate events). On Old-only projects it automatically falls back to `Legacy` without requiring `com.unity.inputsystem`.
- **Custom `InputActionAsset` & Gamepad navigation**: Attach `URUI.InputSystem.InputActionSurfaceInputSource` to `surface.Input.InputSource` to drive `Point`, `Click`, `ScrollWheel`, `Navigate` (2D spatial focus movement + Slider/Numeric stepping), `Submit`, and `Cancel` alongside text editing and IME.
- **Mobile `TouchScreenKeyboard`**: Enabled by default via `surface.Input.EnableVirtualKeyboard = true`, automatically tracking focused text/numeric/password fields, live edits, submit, and cancel restoration on mobile devices.

## 5. Next Steps

- Understand how `Surface`, `Document`, and `ABI14` work together: [Architecture Overview](ARCHITECTURE.md).
- Configure URP RenderGraph integration: [Render Pipeline & URP](RENDER_PIPELINE_URP.md).
- Check supported CSS properties & HTML elements: [HTML/CSS Cheatsheet](HTML_CSS_CHEATSHEET.md).
