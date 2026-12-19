using System;
using System.Collections.Generic;
using System.Linq;
using GpuLens.Models;

namespace GpuLens.Core
{
    public enum Severity { Normal, Tip, Warning }

    /// <param name="Short">A few words for the table ("Playing video in a tab").</param>
    /// <param name="Detail">One or two sentences on what that means.</param>
    /// <param name="Tip">Optional action the user can take.</param>
    public sealed record Explanation(string Short, string Detail, string? Tip, Severity Severity);

    public sealed record AppActivity(
        string Name,
        bool IsBrowser,
        bool IsProtected,
        bool HasWindow,
        bool IsForeground,
        double Gpu,
        IReadOnlyDictionary<string, double> Engines,
        long DedicatedBytes,
        int BackgroundBusySeconds);

    /// <summary>
    /// Turns raw GPU numbers into plain-English explanations, using the app's name and which
    /// GPU engines it uses. Rule-based, so it works offline and instantly.
    /// </summary>
    public static class Insights
    {
        const double Active = 0.5;

        public static Explanation Explain(AppActivity a, int warnAfterSeconds)
        {
            string n = a.Name.ToLowerInvariant();
            double gpu = a.Gpu;
            bool active = gpu >= Active;

            if (n == "gpulens")
                return new("GPU Lens itself", "This is GPU Lens drawing its own window and reading GPU data.", null, Severity.Normal);

            if (a.IsProtected)
            {
                if (n == "dwm")
                    return new("Drawing your desktop",
                        "Desktop Window Manager draws every window, the taskbar and animations. It goes up with high refresh rates, " +
                        "several monitors, transparency effects and videos playing in windows.", null, Severity.Normal);
                if (n == "explorer")
                    return new("Drawing the taskbar and folders", "Windows Explorer draws the taskbar, Start and File Explorer windows.", null, Severity.Normal);
                return active
                    ? new("Windows system work", "Part of Windows. GPU Lens won't end it, because that could crash or freeze your PC.", null, Severity.Normal)
                    : Idle(a);
            }

            Explanation? known = Known(n, a);
            if (known != null) return known;

            if (a.IsBrowser) return Browser(a);

            if (!active) return Idle(a);

            if (!a.HasWindow && a.BackgroundBusySeconds >= warnAfterSeconds)
            {
                bool compute = E(a, "Compute") >= 15;
                return new(compute ? "Heavy GPU compute in the background" : "Busy GPU in the background",
                    $"{a.Name} has no window but has kept your GPU busy for {a.BackgroundBusySeconds} seconds. AI tools, video exports and " +
                    "renders do this on purpose. If you don't recognise it, it could be unwanted work such as a crypto-miner.",
                    "Use ➜ → Open file location to see where it lives before you end it.", Severity.Warning);
            }

            switch (TopEngine(a))
            {
                case "Video Encode":
                    return new("Recording or streaming video",
                        "The GPU's video encoder is compressing video, as it does for screen recording, streaming or video calls.", null, Severity.Normal);
                case "Video Decode":
                    return new("Playing or decoding video", "The GPU's video decoder is playing video. This is efficient and normal.", null, Severity.Normal);
                case "Compute":
                    return a.HasWindow
                        ? new("Running GPU compute", "General-purpose GPU work: AI, rendering, video effects or scientific work.", null, Severity.Normal)
                        : new("GPU compute in the background", "Doing general-purpose GPU work without a window. Fine if it's a tool you use.", null, Severity.Normal);
                case "3D":
                    if (!a.HasWindow)
                        return new("Drawing graphics in the background", "Drawing graphics without a visible window.", null, Severity.Normal);
                    return gpu >= 30
                        ? new("Running a game or 3D app", "Heavy 3D drawing, typical of games, 3D tools and high-frame-rate apps.", null, Severity.Normal)
                        : new("Drawing its window", "Using the GPU to draw its window and animations. Normal for most apps.", null, Severity.Normal);
                case "Copy":
                    return new("Moving data to and from the GPU", "Copying textures, video frames or other data between memory and the GPU.", null, Severity.Normal);
                default:
                    return new("Using the GPU", "Using the GPU's " + TopEngine(a) + " engine.", null, Severity.Normal);
            }
        }

        static Explanation Browser(AppActivity a)
        {
            double c = E(a, "Compute"), d3 = E(a, "3D"), vd = E(a, "Video Decode");
            const string findTab = "Press Shift+Esc in the browser to see which tab uses the most GPU.";
            if (c >= 10)
                return new("A website is using GPU compute",
                    "Something in a tab is running compute work (WebGPU). AI and 3D sites do this, and so do hidden crypto-miners.",
                    findTab + " Close it if you don't need it.", c >= 30 ? Severity.Warning : Severity.Tip);
            if (d3 >= 25)
                return new("A tab is running heavy graphics", "A game, 3D view, WebGL demo or heavy animation in one of the tabs.", findTab, Severity.Tip);
            if (vd >= Active)
                return new("Playing video in a tab", "The GPU decodes the video, which is efficient and normal.", null, Severity.Normal);
            if (a.Gpu >= Active)
                return new("Drawing web pages",
                    "Scrolling, animations and page effects across all tabs. Every tab shares this one browser process.", null, Severity.Normal);
            return Idle(a);
        }

        static Explanation? Known(string n, AppActivity a)
        {
            bool active = a.Gpu >= Active;
            double ve = E(a, "Video Encode"), vd = E(a, "Video Decode"), c = E(a, "Compute");

            switch (n)
            {
                case "discord": return Chat(a, "Discord", "Settings → Advanced");
                case "spotify": return Chat(a, "Spotify", "Settings → Compatibility");
                case "slack": return Chat(a, "Slack", "Preferences → Advanced");
                case "ms-teams":
                case "teams": return ve >= Active ? VideoCall(a, "Teams") : Chat(a, "Teams", "its settings");
                case "whatsapp":
                case "whatsapp.root": return Chat(a, "WhatsApp", "its settings");
                case "telegram": return Chat(a, "Telegram", "Settings → Advanced");

                case "zoom":
                case "cpthost": return ve >= Active ? VideoCall(a, "Zoom") : null;

                case "steamwebhelper":
                    if (!active) return null;
                    return new("Steam's store and library window",
                        "Steam draws its store, library and friends windows as web pages.",
                        a.IsForeground ? null : "Close Steam's window to the tray while you play, or turn off GPU-accelerated rendering in Steam's Interface settings.",
                        a.IsForeground ? Severity.Normal : Severity.Tip);

                case "obs64":
                case "obs32":
                case "obs":
                    return ve >= Active
                        ? new("Recording or streaming with OBS", "OBS is using the GPU's video encoder to record or stream.", null, Severity.Normal)
                        : new("OBS preview", "OBS is drawing its scenes and preview.", null, Severity.Normal);

                case "nvcontainer":
                case "nvidia share":
                case "nvidia overlay":
                case "nvidia app":
                    if (ve >= Active)
                        return new("NVIDIA Instant Replay is recording",
                            "The NVIDIA overlay keeps the last few minutes of your screen recorded in the background.",
                            "Turn off Instant Replay in the NVIDIA app if you don't use it.", Severity.Tip);
                    return active ? new("NVIDIA overlay", "NVIDIA's in-game overlay and recording helper.", null, Severity.Normal) : null;

                case "gamebar":
                case "gamebarftserver":
                case "gamebarpresencewriter":
                case "broadcastdvrserver":
                    if (ve >= Active)
                        return new("Xbox Game Bar is recording",
                            "Game Bar's background recording keeps capturing your games.",
                            "Turn off background recording in Windows Settings → Gaming → Captures if you don't use it.", Severity.Tip);
                    return null;

                case "wallpaper32":
                case "wallpaper64":
                case "wallpaperengine":
                case "lively":
                case "livelywpf":
                    if (!active) return null;
                    return new("Animated wallpaper",
                        "Animated wallpapers draw new frames all the time, even when windows cover them.",
                        "Set it to pause when another app is fullscreen or when you're on battery.", Severity.Tip);

                case "msedgewebview2":
                    if (!active) return null;
                    return new("Web-based part of another app",
                        "Apps like Widgets, Teams, Outlook and many game launchers draw parts of their windows with Edge WebView2. " +
                        "Ending it can break the app that owns it.", null, Severity.Normal);

                case "ollama":
                case "ollama_llama_server":
                case "llama-server":
                case "lm studio":
                case "lmstudio":
                case "koboldcpp":
                case "comfyui":
                    if (!active) return null;
                    return new("Running an AI model", "Local AI models do most of their work on the GPU's Compute engine.", null, Severity.Normal);

                case "python":
                case "pythonw":
                    if (c < Active) return null;
                    return new("Python script using the GPU", "Usually PyTorch, TensorFlow or another AI or data script doing GPU compute.", null, Severity.Normal);

                case "blender":
                case "resolve":
                case "afterfx":
                case "adobe premiere pro":
                case "photoshop":
                case "capcut":
                case "handbrake":
                case "handbrakecli":
                case "ffmpeg":
                    if (!active) return null;
                    return ve >= Active
                        ? new("Exporting video", "Using the GPU's video encoder to export or convert video.", null, Severity.Normal)
                        : new("Editing or rendering", "Creative apps use the GPU for previews, effects and rendering.", null, Severity.Normal);

                case "vlc":
                case "mpc-hc64":
                case "mpc-be64":
                case "potplayer":
                case "potplayermini64":
                case "video.ui":
                case "microsoft.media.player":
                    if (vd < Active) return null;
                    return new("Playing video", "Hardware video decoding. This is efficient and normal.", null, Severity.Normal);
            }
            return null;
        }

        static Explanation Chat(AppActivity a, string app, string where)
        {
            if (a.Gpu < Active) return Idle(a);
            if (a.IsForeground)
                return new("Drawing its window", $"{app} draws its interface with the GPU (hardware acceleration).", null, Severity.Normal);
            string tip = a.Gpu >= 1
                ? $"Turning off hardware acceleration in {app} (look in {where}) would free about {Fmt.Percent(a.Gpu)} of your GPU."
                : $"You can turn off hardware acceleration in {app} (look in {where}) if you want it to leave the GPU alone.";
            return new("Using the GPU in the background", $"{app} draws its interface with the GPU (hardware acceleration), even when it's in the background.", tip, Severity.Tip);
        }

        static Explanation VideoCall(AppActivity a, string app) =>
            new("Video call (sending your camera)", $"{app} is using the GPU's video encoder to send your camera or screen.", null, Severity.Normal);

        static Explanation Idle(AppActivity a) =>
            new("Idle",
                a.DedicatedBytes > 0
                    ? $"Has {Fmt.Bytes(a.DedicatedBytes)} of GPU memory open but isn't doing any GPU work right now."
                    : "Has the GPU open but isn't using it right now.",
                null, Severity.Normal);

        static double E(AppActivity a, string engine) => a.Engines.TryGetValue(engine, out double v) ? v : 0;

        static string TopEngine(AppActivity a) =>
            a.Engines.Count == 0 ? "" : a.Engines.OrderByDescending(kv => kv.Value).First().Key;
    }
}
