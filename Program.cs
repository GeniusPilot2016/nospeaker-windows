// NO SPEAKER for Windows - experimental speech and beat through the motherboard PC speaker (PWM on port 0x61) utility
// Copyright (C) 2026 GeniusPilot2016
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

// nospeaker · Windows port (experimental)
//
// Renders speech, tones, melody, and beat to 8-bit PCM and plays them through the motherboard PC speaker
// with SystemSpeakerUtility.PlayPCMSoundAsPWM (PawnIO PcSpeaker module, software PWM on port 0x61).
//
// Speech: Windows' own voice (System.Speech) renders each line into memory instead of macOS `say`.
//
// Requirements: Windows x64, PawnIO driver installed, a motherboard with a real PC speaker/buzzer
// (many modern boards have none), and the PcSpeaker module in your Resources.
//
// csproj: <TargetFramework>net8.0-windows</TargetFramework> + <PackageReference Include="System.Speech" Version="8.*" />
//
//   nospeaker                  the show
//   nospeaker "any words"      say something
//   nospeaker --sweep          a rising tone
//   --voice <name>             any installed voice
//   --rate <hz>                PCM sample rate (default 8000, 6000-11025 sensible)
//   --nocal                    skip timing calibration
//   --plain                    no banner

using nospeaker_windows;
using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Text;

namespace ConsoleApp1;

static class Program
{
    static int Rate = 8000;            // rate the audio is synthesised at
    static int PlayRate = 8000;        // rate handed to the PWM player (calibrated)
    static string? VoiceName;
    static volatile bool Quit;
    static volatile bool Stop;         // stops the key/redraw thread (separate from Quit, which only skips parts)
    static volatile bool KeysEnabled = true;
    static long TotalSamples;
    static readonly Random Rng = new(1234);
    static SystemSpeakerUtility? Speaker;

    // DOS TUI state
    static bool UiActive;
    static bool PlainBanner;
    static string CurrentPartLabel = "READY";
    static string CurrentPartNote = "";
    static string? LastCaption;
    static bool ShowingCredits;
    static int LastWinW = -1;          // size of the last frame that was drawn COMPLETELY (-1 = needs a redraw)
    static int LastWinH = -1;
    static readonly object UiLock = new();

    // Own line editor state (so the prompt can be redrawn after a resize)
    static volatile bool InputActive;
    static string CurrentPrompt = "";
    static string CurrentPlaceholder = "";
    static readonly StringBuilder InputBuffer = new();

    // Live visuals (animation thread): what scene is on, what is playing right now, and the show's constants
    enum Scene { Intro, Heart, Talk, Sweep, Sing, Beat, Say, Credits }
    struct VCell { public char Ch; public ConsoleColor Fg, Bg; }

    const int VizRows = 8, VizMaxW = 96, VizX = 3;
    const int WinRows = 14, WinMaxW = VizMaxW + 6;
    const ConsoleColor VBg = ConsoleColor.Black, FrameBg = ConsoleColor.DarkBlue;
    static readonly VCell[] VizBuf = new VCell[WinRows * WinMaxW];
    static VCell[]? VizShown;                      // what is on screen now, so only changed cells are written
    static int VizW = VizMaxW;
    static volatile Scene CurrentScene = Scene.Intro;
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static double ClockNow => Clock.Elapsed.TotalSeconds;
    static double ShowStart;

    static float[]? PlayPcm;                       // set by Play(), read by the animation thread
    static double PlayDur;
    static long PlayT0;
    static volatile bool Playing;

    static int LoadDone;
    const int LoadTotal = 4;
    const double SweepSeconds = 6;
    const int GrooveBars = 4, GrooveRapBar = 1;
    const double GrooveBpm = 92;
    static readonly List<(string Name, double Start, double Len, double Sounding)> MelodyNotes = new();
    static readonly string[] RollNotes = { "C7", "A6", "G6", "E6", "C6", "A5" };
    const string KickPat = "X.........X..x..", SnarePat = "....X.......X...", HatPat = "x.x.x.x.x.x.xxx.";
    static readonly float[] SpecSm = new float[VizMaxW];
    static float[]? Hann;

    // Caption sync: the letters follow the speech's own loudness, so they appear as it is actually spoken.
    static volatile bool CapLive;
    static volatile double[]? CapCum;      // cumulative loudness per 10 ms of the spoken line
    static volatile double[]? CapW;        // cumulative weight of the caption's characters
    static double CapStart;                // where the spoken line starts inside what is playing (rap: 1 bar in)

    /// One snapshot of the window size and every row/column derived from it.
    /// All drawing code receives the same Layout, so a resize in the middle of a redraw can't mix two sizes.
    readonly record struct Layout(int W, int H)
    {
        public bool TooSmall => W < 24 || H < 10;
        public int SafeW => Math.Max(1, W - 1);
        public int InnerW => Math.Max(1, SafeW - 3);
        public int FrameTop => 1;
        public int FrameBottom => Math.Max(FrameTop + 2, H - 3);
        public int ShadowRow => Math.Min(H - 2, FrameBottom + 1);
        public int StatusRow => H - 1;
        public int StageRow => Math.Clamp(FrameBottom - 3, 2, Math.Max(2, FrameBottom - 1));
        public int PromptRow => Math.Max(2, FrameBottom - 1);

        // The step window: 13 rows (title bar, 8 rows of visual, divider, 2 caption rows, bottom edge) + 1 row of shadow.
        // It sits above the prompt row and replaces the old stage text.
        public bool HasViz => !TooSmall && InnerW >= 28 && FrameBottom - 16 >= FrameTop + 1;
        public int WinBottom => FrameBottom - 3;
        public int WinTop => WinBottom - 12;
        public int VizW => Math.Min(VizMaxW, InnerW - 8);
        public int WinLeft => 1 + Math.Max(0, (InnerW - (VizW + 6)) / 2);
    }

    static readonly string[] LogoLines =
    {
        "    _   __ ____      _____  ____   ______ ___     __ __  ______ ____",
        "   / | / // __ \\    / ___/ / __ \\ / ____//   |   / //_/ / ____// __ \\",
        "  /  |/ // / / /    \\__ \\ / /_/ // __/  / /| |  / ,<   / __/  / /_/ /",
        " / /|  // /_/ /    ___/ // ____// /___ / ___ | / /| | / /___ / _, _/",
        "/_/ |_| \\____/    /____//_/    /_____//_/  |_|/_/ |_|/_____//_/ |_|" ,
        "                                                                   ",
        "    ____              _       ___           __",
        "   / __/__  _____    | |     / (_)___  ____/ /___ _      _______",
        "  / /_/ _ \\/ ___/    | | /| / / / __ \\/ __  / __ \\ | /| / / ___/",
        " / __/ /_/ / /       | |/ |/ / / / / / /_/ / /_/ / |/ |/ (__  )",
        "/_/  \\____/_/        |__/|__/_/_/ /_/\\__,_/\\____/|__/|__/____/",
        "                                                                ",
        "   voice synthesis => PC speaker PWM (Windows port, experimental)"
    };

    // ---------------------------------------------------------------- entry

    static int Main(string[] argv)
    {
        var args = argv.ToList();
        if (Flag(args, "--help") || Flag(args, "-h")) { Help(); return 0; }

        bool sweepOnly = Flag(args, "--sweep");
        bool noCal = Flag(args, "--nocal");
        bool plain = Flag(args, "--plain");
        VoiceName = Option(args, "--voice");
        var rateText = Option(args, "--rate");
        if (rateText != null && int.TryParse(rateText, out var r)) Rate = Math.Clamp(r, 4000, 16000);
        PlayRate = Rate;

        var unknown = args.FirstOrDefault(a => a.StartsWith('-'));
        if (unknown != null) { Console.Error.WriteLine($"\"{unknown}\" isn't an option. See --help."); return 64; }

        Console.CancelKeyPress += (_, e) => { e.Cancel = true; Quit = true; SystemSpeakerUtility.StopRequested = true; };

        // The console's default OEM code page (437/850) best-fit-maps some Unicode glyphs (… • ♪ ♥) to control
        // bytes, and a BEL (0x07) makes Windows play its default "ding". Write UTF-8 instead.
        if (!Console.IsOutputRedirected)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
        }

        if (!IsRunningAsAdmin())
        {
            ShowAdminRequiredDialogAndExit();
            return 1;
        }

        if (!PawnIOWrapper.IsDllExists())
        {
            ShowPawnIoNotLoadedAndExit();
            return 1;
        }

        try { Speaker = new SystemSpeakerUtility(); }
        catch (Exception ex)
        {
            Console.Error.WriteLine("\n  nospeaker can't open the PC speaker.\n");
            Console.Error.WriteLine("  Install PawnIO, run as administrator, and make sure the PcSpeaker module is built in.");
            Console.Error.WriteLine("  " + ex.Message + "\n");
            return 1;
        }

        try
        {
            if (!noCal) Calibrate();

            if (sweepOnly || args.Count > 0)
            {
                if (sweepOnly) { Console.WriteLine("sweeping 100 Hz => 3 kHz..."); Play(Sweep(5)); }
                if (args.Count > 0)
                {
                    var text = FilterUserSpeech(string.Join(' ', args));
                    Console.WriteLine($"speaker: “{Clean(text)}”");
                    Play(RenderSpeech(text), text);
                }
                return 0;
            }

            Show(plain);
        }
        catch (Exception ex)
        {
            Stop = true;
            ExitDosUi();
            Console.Error.WriteLine("\n  Something went wrong: " + ex.Message);
            return 1;
        }
        finally
        {
            Stop = true;
            ExitDosUi();
        }
        return 0;
    }

    static bool IsRunningAsAdmin()
    {
        if (!OperatingSystem.IsWindows()) return true;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    // ---------------------------------------------------------------- error dialogs (resize-safe)

    static void ShowAdminRequiredDialogAndExit() =>
        ShowDialogAndWait(
            " ADMIN REQUIRED ",
            " Administrator Required ",
            new[] { "This program requires Administrator privileges", "to access the PC speaker PWM driver." },
            "Administrator privileges are required to run NOSPEAKER.");

    static void ShowPawnIoNotLoadedAndExit() =>
        ShowDialogAndWait(
            " PAWNIO NOT LOADED ",
            " PawnIO Not Loaded ",
            new[] { "PawnIO is not loaded.", "PawnIO driver/DLL is not available." },
            "PawnIO is not loaded.");

    /// Shows a DOS-style modal and waits for Enter/Space. Redraws completely if the window is resized meanwhile.
    static void ShowDialogAndWait(string topRight, string title, string[] msgLines, string plainMessage)
    {
        if (Console.IsOutputRedirected)
        {
            Console.Error.WriteLine(plainMessage);
            return;
        }

        try
        {
            SetCursorVisible(false);
            int lastW = -1, lastH = -1;

            while (true)
            {
                if (Console.KeyAvailable)
                {
                    var key = Console.ReadKey(true).Key;
                    if (key == ConsoleKey.Enter || key == ConsoleKey.Spacebar) break;
                }

                int w, h;
                try { w = Console.WindowWidth; h = Console.WindowHeight; }
                catch { break; }

                if (w != lastW || h != lastH)
                {
                    try
                    {
                        SyncBuffer(w, h);
                        DrawDialog(w, h, topRight, title, msgLines);
                        // only remember the size if it did not change while we were drawing
                        if (Console.WindowWidth == w && Console.WindowHeight == h) { lastW = w; lastH = h; }
                    }
                    catch (ArgumentOutOfRangeException) { }
                    catch (IOException) { }
                }

                Thread.Sleep(30);
            }
        }
        finally
        {
            Console.ResetColor();
            try
            {
                SyncBuffer(Console.WindowWidth, Console.WindowHeight);
                Console.Clear();
                Console.CursorVisible = true;
            }
            catch { }
        }
    }

    static void DrawDialog(int w, int h, string topRight, string title, string[] msgLines)
    {
        int safeW = Math.Max(20, w - 1);

        Console.BackgroundColor = ConsoleColor.DarkBlue;
        Console.ForegroundColor = ConsoleColor.Gray;
        Console.Clear();

        Console.SetCursorPosition(0, 0);
        Console.BackgroundColor = ConsoleColor.Gray;
        Console.ForegroundColor = ConsoleColor.Black;
        string topLeft = " nospeaker-windows.exe ";
        Console.Write((topLeft + new string(' ', Math.Max(0, safeW - topLeft.Length - topRight.Length)) + topRight)[..safeW]);

        int boxW = Math.Min(58, Math.Max(46, safeW - 8));
        boxW = Math.Max(20, Math.Min(boxW, safeW - 2));
        int boxH = 9;
        int left = Math.Max(0, (safeW - boxW) / 2);
        int top = Math.Max(2, (h - boxH) / 2);
        int innerW = boxW - 2;

        // 3D drop shadow (right + bottom)
        Console.ForegroundColor = ConsoleColor.Black;
        Console.BackgroundColor = ConsoleColor.DarkBlue;
        for (int r = top + 1; r <= top + boxH; r++)
        {
            Console.SetCursorPosition(Math.Min(left + 2, Math.Max(0, w - 1 - boxW)), r);
            Console.Write(new string('█', boxW));
        }

        // Gray dialog box with single-line border and centered title
        string t = title.Length <= innerW ? title : title[..innerW];
        int padL = (innerW - t.Length) / 2;
        int padR = innerW - t.Length - padL;
        string topBorder = "┌" + new string('─', padL) + t + new string('─', padR) + "┐";

        Console.BackgroundColor = ConsoleColor.Gray;
        Console.ForegroundColor = ConsoleColor.Black;
        Console.SetCursorPosition(left, top);
        Console.Write(topBorder);

        for (int i = 1; i < boxH - 1; i++)
        {
            Console.SetCursorPosition(left, top + i);
            Console.Write("│" + new string(' ', innerW) + "│");
        }

        for (int i = 0; i < msgLines.Length; i++)
        {
            string line = msgLines[i];
            if (line.Length > innerW - 4) line = line[..(innerW - 4)];
            int lineCol = left + 1 + Math.Max(1, (innerW - line.Length) / 2);
            Console.SetCursorPosition(lineCol, top + 2 + i);
            Console.Write(line);
        }

        string okBtn = "< OK >";
        int btnCol = left + 1 + Math.Max(1, (innerW - okBtn.Length) / 2);
        Console.SetCursorPosition(btnCol, top + boxH - 2);
        Console.ForegroundColor = ConsoleColor.White;
        Console.BackgroundColor = ConsoleColor.DarkGray;
        Console.Write(okBtn);

        Console.SetCursorPosition(left, top + boxH - 1);
        Console.ForegroundColor = ConsoleColor.Black;
        Console.BackgroundColor = ConsoleColor.Gray;
        Console.Write("└" + new string('─', innerW) + "┘");
    }

    static void Help() => Console.WriteLine("""
        NO SPEAKER · for Windows  (PC speaker port, experimental)
        Plays speech, tones and a beat through the motherboard PC speaker using PWM.

          nospeaker                    the show (space skips a part, q goes to the end)
          nospeaker "any words"        just say something
          nospeaker --sweep            a rising tone
          --voice <name>               an installed Windows voice
          --rate <hz>                  PCM sample rate, default 8000
          --nocal                      skip timing calibration
          --plain                      no banner

        Needs the PawnIO driver and a board with a real PC speaker. Mute your PC speakers: you won't need them.
        """);

    static bool Flag(List<string> a, string f) { int i = a.IndexOf(f); if (i < 0) return false; a.RemoveAt(i); return true; }
    static string? Option(List<string> a, string f)
    {
        int i = a.IndexOf(f);
        if (i < 0) return null;
        if (i + 1 >= a.Count || a[i + 1].StartsWith('-')) { Console.Error.WriteLine($"{f} needs a value."); Environment.Exit(64); }
        var v = a[i + 1]; a.RemoveRange(i, 2); return v;
    }

    // ---------------------------------------------------------------- the show

    const int Parts = 9;

    static void Show(bool plain)
    {
        var started = Stopwatch.StartNew();
        InitDosUi(plain);
        StartKeys();
        ShowStart = ClockNow;
        StartAnim();

        string greeting = GreetingLine();
        const string rapLine = "No speaker. No wires. Just a beep and a beat.";
        const string turnLine = "Your turn. Type something.";
        const string byeLine = "Okay. Back to beeping.";

        Part(1, "LOADING", "preparing the voice...");
        var vGreeting = RenderSpeech(greeting); LoadDone = 1;
        var vRap = RenderSpeech(rapLine); LoadDone = 2;
        var vTurn = RenderSpeech(turnLine); LoadDone = 3;
        var vBye = RenderSpeech(byeLine); LoadDone = 4;
        Pause(0.5);

        if (!Quit) { Part(2, "WAKING UP", "♥ heartbeat"); Play(Heartbeat()); }
        if (!Quit) { Part(3, "FIRST WORDS", ""); Play(vGreeting, greeting); Pause(0.5); }
        if (!Quit) { Part(4, "SWEEP", "100 Hz => 3 kHz"); Play(Sweep(SweepSeconds)); Pause(0.3); }
        if (!Quit) { Part(5, "MELODY", "♪ an original hook"); Play(Melody()); Pause(0.3); }
        if (!Quit) { Part(6, "BEAT + RAP", "92 bpm · kick, snare, hats and bass from one speaker"); Play(Groove(GrooveBars, GrooveRapBar, vRap), rapLine, vRap, GrooveRapBar * 16 * 15.0 / GrooveBpm); Pause(0.3); }
        if (!Quit) { Part(7, "YOUR TURN", ""); Play(vTurn, turnLine); }
        if (!Quit) { Part(8, "SAY ANYTHING", "empty line = credits (5 lines max)"); SayAnything(); }

        // Credits
        Quit = false;
        ShowingCredits = true;
        CurrentScene = Scene.Credits;
        CurrentPartLabel = $"[{Parts:00}/{Parts:00}] CREDITS";
        CurrentPartNote = "nospeaker-windows.exe";
        LastCaption = null;
        PrintCredits();
        Play(vBye, byeLine);
        Play(Sparkle());

        KeysEnabled = false;
        Stop = true;
        ExitDosUi();
        PrintCredits();
    }

    static void SayAnything()
    {
        KeysEnabled = false;   // the line editor below reads the keyboard itself
        string[] tips = { "can you hear me?", "this is a buzzer", "nobody believes me", "hello from the motherboard" };
        for (int n = 0; n < 5 && !Quit; n++)
        {
            string trying = tips[n % tips.Length];
            var text = ReadInputLine("  > ", trying).Trim();
            if (text.Length == 0 || Quit) break;
            text = FilterUserSpeech(text);
            Play(RenderSpeech(text), text);
        }
        KeysEnabled = true;
    }

    static string GreetingLine()
    {
        int h = DateTime.Now.Hour;
        string hello = h < 5 ? "You're up late." : h < 12 ? "Good morning." : h < 17 ? "Good afternoon." : h < 22 ? "Good evening." : "You're up late.";
        return $"{hello} I'm your motherboard. I have a speaker. It's not a good one.";
    }

    // ---------------------------------------------------------------- console & DOS 3D TUI

    static void Banner()
    {
        Console.ForegroundColor = ConsoleColor.White;
        Console.WriteLine(@"
    _   __ ____      _____  ____   ______ ___     __ __  ______ ____
   / | / // __ \    / ___/ / __ \ / ____//   |   / //_/ / ____// __ \
  /  |/ // / / /    \__ \ / /_/ // __/  / /| |  / ,<   / __/  / /_/ /
 / /|  // /_/ /    ___/ // ____// /___ / ___ | / /| | / /___ / _, _/
/_/ |_| \____/    /____//_/    /_____//_/  |_|/_/ |_|/_____//_/ |_|

      ____              _       ___           __
     / __/__  _____    | |     / (_)___  ____/ /___ _      _______
    / /_/ _ \/ ___/    | | /| / / / __ \/ __  / __ \ | /| / / ___/
   / __/ /_/ / /       | |/ |/ / / / / / /_/ / /_/ / |/ |/ (__  )
  /_/  \____/_/        |__/|__/_/_/ /_/\\__,_/\____/|__/|__/____/
        ");
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.WriteLine("   voice synthesis => PC speaker PWM (Windows port, experimental)");
        Console.ResetColor();
    }

    static void SetCursorVisible(bool visible)
    {
        if (!OperatingSystem.IsWindows() || Console.IsOutputRedirected) return;
        try { Console.CursorVisible = visible; } catch { }
    }

    /// Makes the buffer match the window size and keeps the viewport at (0, 0) so scrollbars don't linger
    /// after maximizing and restoring.
    static void SyncBuffer(int w, int h)
    {
        if (!OperatingSystem.IsWindows() || Console.IsOutputRedirected) return;
        try
        {
            if (Console.WindowLeft != 0 || Console.WindowTop != 0)
            {
                Console.SetWindowPosition(0, 0);
            }

            if (Console.BufferWidth == w && Console.BufferHeight == h) return;

            int bw = Math.Max(Console.BufferWidth, w);
            int bh = Math.Max(Console.BufferHeight, h);
            if (bw != Console.BufferWidth || bh != Console.BufferHeight)
            {
                Console.SetBufferSize(bw, bh);
            }

            if (Console.BufferWidth != w || Console.BufferHeight != h)
            {
                Console.SetBufferSize(w, h);
            }

            if (Console.WindowLeft != 0 || Console.WindowTop != 0)
            {
                Console.SetWindowPosition(0, 0);
            }
        }
        catch
        {
            // Some terminal hosts (such as Windows Terminal) manage the scrollback buffer themselves.
        }
    }

    /// Makes text safe to write to the console: no control characters (BEL, CR, ESC...) ever reach it,
    /// and the ellipsis becomes three dots, which every code page can represent.
    static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new StringBuilder(text.Length + 2);
        foreach (char c in text)
        {
            if (c == '\u2026') sb.Append("...");
            else if (char.IsControl(c)) sb.Append(' ');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    static void InitDosUi(bool plain)
    {
        PlainBanner = plain;
        ShowingCredits = false;
        if (Console.IsOutputRedirected)
        {
            UiActive = false;
            if (!plain) Banner();
            return;
        }

        try
        {
            UiActive = true;
            LastWinW = -1;
            LastWinH = -1;
            DrawDosChrome(force: true);
        }
        catch
        {
            UiActive = false;
            Console.ResetColor();
            if (!plain) Banner();
        }
    }

    static void ExitDosUi()
    {
        lock (UiLock)
        {
            if (!UiActive) return;
            UiActive = false;
            InputActive = false;
            try
            {
                Console.ResetColor();
                SyncBuffer(Console.WindowWidth, Console.WindowHeight);
                Console.Clear();
                SetCursorVisible(true);
            }
            catch { }
        }
    }

    /// Full, flicker-tolerant redraw. Takes ONE size snapshot, waits for a drag to settle, clears with the right
    /// colours, draws every layer from that snapshot, and only remembers the size if the whole frame succeeded
    /// and the window did not change meanwhile. If anything fails, LastWin is reset so the timer retries.
    static void DrawDosChrome(bool force = false)
    {
        if (!UiActive) return;

        int w, h;
        try { w = Console.WindowWidth; h = Console.WindowHeight; }
        catch { return; }

        if (!force && w == LastWinW && h == LastWinH) return;

        if (!force)
        {
            // Debounce: don't redraw in the middle of a drag; try again on the next tick.
            Thread.Sleep(60);
            try { if (w != Console.WindowWidth || h != Console.WindowHeight) return; }
            catch { return; }
        }

        lock (UiLock)
        {
            if (!UiActive) return;
            try
            {
                var L = new Layout(w, h);

                SetCursorVisible(false);
                SyncBuffer(w, h);

                // Wipe every stale cell with the right colours (new cells after growing, old frame after shrinking).
                Console.BackgroundColor = ConsoleColor.DarkBlue;
                Console.ForegroundColor = ConsoleColor.Gray;
                Console.Clear();
                VizShown = null;                       // the visual must be repainted completely

                if (!L.TooSmall)
                {
                    DrawFrame(L);
                    if (!L.HasViz) { if (ShowingCredits) DrawCredits(L); else DrawStage(L); }
                    DrawPromptRow(L);
                }

                // Window changed while we were drawing? Then this frame is not trustworthy: retry next tick.
                if (Console.WindowWidth == w && Console.WindowHeight == h)
                {
                    LastWinW = w;
                    LastWinH = h;
                }
                else
                {
                    LastWinW = -1;
                    LastWinH = -1;
                }
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException || ex is IOException || ex is InvalidOperationException)
            {
                LastWinW = -1;
                LastWinH = -1;
            }
            finally
            {
                if (InputActive) SetCursorVisible(true);
            }
        }
    }

    static void DrawFrame(Layout L)
    {
        int safeW = L.SafeW, innerW = L.InnerW;
        int frameTop = L.FrameTop, frameBottom = L.FrameBottom;

        // Top DOS menu/title bar
        Console.SetCursorPosition(0, 0);
        Console.BackgroundColor = ConsoleColor.Gray;
        Console.ForegroundColor = ConsoleColor.Black;
        string topLeft = " nospeaker-windows.exe  PWM-0x61 ";
        string topRight = GetVersion() + " ";
        if (topLeft.Length + topRight.Length > safeW)
            Console.Write((topLeft + topRight)[..safeW]);
        else
            Console.Write(topLeft + new string(' ', safeW - topLeft.Length - topRight.Length) + topRight);

        // Main 3D-framed DOS window
        Console.BackgroundColor = ConsoleColor.DarkBlue;
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.SetCursorPosition(0, frameTop);
        Console.Write("╔" + new string('═', innerW) + "╗");

        string emptyInner = new string(' ', innerW);
        for (int r = frameTop + 1; r < frameBottom; r++)
        {
            Console.SetCursorPosition(0, r);
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.BackgroundColor = ConsoleColor.DarkBlue;
            Console.Write("║" + emptyInner + "║");
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.BackgroundColor = ConsoleColor.Black;
            Console.Write("█");
        }

        Console.SetCursorPosition(0, frameBottom);
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.BackgroundColor = ConsoleColor.DarkBlue;
        Console.Write("╚" + new string('═', innerW) + "╝");
        Console.ForegroundColor = ConsoleColor.DarkGray;
        Console.BackgroundColor = ConsoleColor.Black;
        Console.Write("█");

        // Bottom 3D drop shadow strip
        if (L.ShadowRow > frameBottom && L.ShadowRow < L.StatusRow)
        {
            Console.SetCursorPosition(1, L.ShadowRow);
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.BackgroundColor = ConsoleColor.Black;
            Console.Write(new string('▀', Math.Min(safeW - 1, innerW + 2)));
        }

        // Bottom DOS status / function bar
        Console.SetCursorPosition(0, L.StatusRow);
        Console.BackgroundColor = ConsoleColor.Gray;
        Console.ForegroundColor = ConsoleColor.Black;
        string status = " [SPACE] Skip Part   [TAB] Fill Try   [Q/ESC] Credits/Quit   [ENTER] Next ";
        Console.Write(status.Length <= safeW ? status.PadRight(safeW) : status[..safeW]);

        int row = frameTop + 1;
        int logoRows;
        if (L.HasViz)
        {
            int avail = L.WinTop - 3;   // rows between the top of the frame and the separator above the visual
            logoRows = avail >= LogoLines.Length ? LogoLines.Length : avail >= 5 ? 5 : 0;
        }
        else
        {
            logoRows = Math.Max(0, frameBottom - frameTop - 7);
        }

        if (!PlainBanner)
        {
            for (int i = 0; i < LogoLines.Length && i < logoRows; i++, row++)
            {
                Console.SetCursorPosition(1, row);
                Console.BackgroundColor = ConsoleColor.DarkBlue;
                Console.ForegroundColor = i == LogoLines.Length - 1 ? ConsoleColor.DarkCyan : ConsoleColor.White;
                string line = LogoLines[i];
                int avail = Math.Max(0, innerW - 1);
                if (line.Length > avail) line = line[..avail];
                Console.Write(" " + line);
            }
        }

        // Separator inside window if enough vertical space exists
        int sepRow = L.HasViz ? L.WinTop - 1 : row;
        if ((L.HasViz || row < frameBottom - 2) && innerW >= 2)
        {
            Console.SetCursorPosition(0, sepRow);
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.BackgroundColor = ConsoleColor.DarkBlue;
            Console.Write("╟" + new string('─', innerW) + "╢");
        }
    }

    static void DrawStage(Layout L)
    {
        int stageInnerW = Math.Max(0, L.InnerW - 2);
        int maxTextW = Math.Max(1, L.InnerW - 3);

        string partText = Clean(CurrentPartLabel + (CurrentPartNote.Length > 0 ? "  " + CurrentPartNote : ""));
        if (partText.Length > maxTextW) partText = partText[..maxTextW];

        Console.BackgroundColor = ConsoleColor.DarkBlue;
        Console.SetCursorPosition(2, L.StageRow);
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.Write((" " + partText).PadRight(stageInnerW)[..stageInnerW]);

        if (L.StageRow + 1 < L.FrameBottom)
        {
            string capLine = LastCaption != null ? "  “" + Clean(LastCaption) + "”" : "";
            if (capLine.Length > stageInnerW) capLine = capLine[..stageInnerW];
            Console.SetCursorPosition(2, L.StageRow + 1);
            Console.ForegroundColor = ConsoleColor.White;
            Console.Write(capLine.PadRight(stageInnerW)[..stageInnerW]);
        }
    }

    /// Updates the stage text. Cheap path only when the frame on screen matches the current window size;
    /// otherwise the full redraw (which includes the stage) is used.
    static void RefreshDosStage(string? typedCaption = null, bool forceRedraw = false)
    {
        if (typedCaption != null) LastCaption = typedCaption;
        if (!UiActive) return;

        if (forceRedraw)
        {
            // With the step window the part change is just state: the animation thread repaints the window.
            try
            {
                int fw = Console.WindowWidth, fh = Console.WindowHeight;
                if (fw == LastWinW && fh == LastWinH && new Layout(fw, fh).HasViz) return;
            }
            catch { }
            DrawDosChrome(force: true);
            return;
        }
        if (ShowingCredits) return;

        lock (UiLock)
        {
            if (!UiActive) return;
            try
            {
                int w = Console.WindowWidth, h = Console.WindowHeight;
                if (w != LastWinW || h != LastWinH) return;   // chrome is stale; the timer will redraw it
                var L = new Layout(w, h);
                if (L.TooSmall) return;
                if (L.HasViz) return;                          // the step window shows the caption
                DrawStage(L);
                DrawPromptRow(L);                              // put the cursor back if the prompt is active
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException || ex is IOException || ex is InvalidOperationException)
            {
                LastWinW = -1;
                LastWinH = -1;
            }
        }
    }

    // ---------------------------------------------------------------- line editor (redraw-safe)

    /// Draws the prompt + what the user has typed so far (or placeholder if empty), and leaves the cursor right after typed text.
    static void DrawPromptRow(Layout L)
    {
        if (!InputActive) return;
        if (L.HasViz) { SetCursorVisible(false); return; }   // typed inside the step window instead

        int maxW = Math.Max(1, L.InnerW - 3);
        string p = Clean(CurrentPrompt).TrimStart();
        string txt = Clean(InputBuffer.ToString());
        string ph = txt.Length == 0 ? Clean(CurrentPlaceholder) : "";

        int avail = maxW - p.Length;
        if (avail <= 0)
        {
            p = p[..maxW];
            txt = "";
            ph = "";
            avail = 0;
        }
        else if (txt.Length > avail - 1)
        {
            txt = txt[^Math.Max(0, avail - 1)..];
            ph = "";
        }
        else if (ph.Length > avail - 1)
        {
            ph = ph[..(avail - 1)];
        }

        Console.BackgroundColor = ConsoleColor.DarkBlue;
        Console.SetCursorPosition(2, L.PromptRow);
        Console.Write(new string(' ', Math.Max(0, L.InnerW - 2)));

        Console.SetCursorPosition(2, L.PromptRow);
        Console.ForegroundColor = ConsoleColor.Green;
        Console.Write(p);
        Console.ForegroundColor = ConsoleColor.White;
        Console.Write(txt);
        if (txt.Length == 0 && ph.Length > 0)
        {
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.Write(ph);
            Console.SetCursorPosition(2 + p.Length, L.PromptRow);
        }
        SetCursorVisible(true);
    }

    static void RedrawPrompt()
    {
        lock (UiLock)
        {
            if (!UiActive || !InputActive) return;
            try
            {
                int w = Console.WindowWidth, h = Console.WindowHeight;
                if (w != LastWinW || h != LastWinH) { DrawDosChrome(force: true); return; }
                var L = new Layout(w, h);
                if (!L.TooSmall) DrawPromptRow(L);
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException || ex is IOException || ex is InvalidOperationException)
            {
                LastWinW = -1;
                LastWinH = -1;
            }
        }
    }

    /// Reads a line with ReadKey instead of Console.ReadLine, so the text is ours to redraw after every resize.
    static string ReadInputLine(string prompt, string placeholder = "")
    {
        if (!UiActive)
        {
            Console.Write(string.IsNullOrEmpty(placeholder) ? prompt : $"{prompt}[{placeholder}]: ");
            return Console.ReadLine() ?? "";
        }

        lock (UiLock)
        {
            CurrentPrompt = prompt;
            CurrentPlaceholder = placeholder;
            InputBuffer.Clear();
            InputActive = true;
        }
        RedrawPrompt();

        try
        {
            while (!Quit && !Stop)
            {
                if (!Console.KeyAvailable) { Thread.Sleep(15); continue; }

                var k = Console.ReadKey(true);
                if (k.Key == ConsoleKey.Enter) break;

                lock (UiLock)
                {
                    if (k.Key == ConsoleKey.Tab)
                    {
                        if (InputBuffer.Length == 0 && !string.IsNullOrEmpty(CurrentPlaceholder))
                        {
                            string fill = Clean(CurrentPlaceholder);
                            if (fill.Length > 200) fill = fill[..200];
                            InputBuffer.Clear();
                            InputBuffer.Append(fill);
                        }
                    }
                    else if (k.Key == ConsoleKey.Backspace) { if (InputBuffer.Length > 0) InputBuffer.Length--; }
                    else if (k.Key == ConsoleKey.Escape) InputBuffer.Clear();
                    else if (!char.IsControl(k.KeyChar) && InputBuffer.Length < 200) InputBuffer.Append(k.KeyChar);
                }
                RedrawPrompt();
            }
        }
        finally
        {
            lock (UiLock)
            {
                InputActive = false;
                CurrentPrompt = "";
                CurrentPlaceholder = "";
                try
                {
                    if (UiActive)
                    {
                        int w = Console.WindowWidth, h = Console.WindowHeight;
                        var L = new Layout(w, h);
                        if (!L.TooSmall && w == LastWinW && h == LastWinH)
                        {
                            Console.BackgroundColor = ConsoleColor.DarkBlue;
                            Console.SetCursorPosition(2, L.PromptRow);
                            Console.Write(new string(' ', Math.Max(0, L.InnerW - 2)));
                        }
                        SetCursorVisible(false);
                    }
                }
                catch { }
            }
        }

        string result;
        lock (UiLock) result = InputBuffer.ToString();
        return result;
    }

    // ---------------------------------------------------------------- credits

    static readonly string[] CreditLines =
    {
        "CREDITS · nospeaker-windows.exe",
        "Developed by  : GeniusPilot2016, which is developer of NeoBleeper",
        "Aim           : Mockup of https://github.com/os6/nospeaker",
        "Audio & Synth : 8-bit PCM via PWM (port 0x61)",
        "Voice Engine  : Windows System.Speech",
        "Kernel Bridge : PawnIO (PcSpeaker module)"
    };

    static void DrawCredits(Layout L)
    {
        int startRow = Math.Clamp(L.FrameBottom - 6, 2, Math.Max(2, L.FrameBottom - 1));
        int availW = Math.Max(1, L.InnerW - 3);

        Console.BackgroundColor = ConsoleColor.DarkBlue;
        for (int i = 0; i < CreditLines.Length && startRow + i < L.FrameBottom; i++)
        {
            Console.SetCursorPosition(2, startRow + i);
            Console.ForegroundColor = i == 0 ? ConsoleColor.Yellow : (i % 2 == 1 ? ConsoleColor.White : ConsoleColor.Cyan);
            string line = CreditLines[i];
            if (line.Length > availW) line = line[..availW];
            Console.Write(line.PadRight(availW)[..availW]);
        }
    }

    static void PrintCredits()
    {
        if (!UiActive)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine("  === NOSPEAKER · CREDITS ===");
            Console.ForegroundColor = ConsoleColor.White;
            Console.WriteLine("  Developed by  : GeniusPilot2016, which is developer of NeoBleeper");
            Console.WriteLine("  Aim           : Mockup of https://github.com/os6/nospeaker");
            Console.WriteLine("  Audio & Synth : 8-bit PCM via PWM (port 0x61)");
            Console.WriteLine("  Voice Engine  : Windows System.Speech");
            Console.WriteLine("  Kernel Bridge : PawnIO (PcSpeaker module)");
            Console.ResetColor();
            return;
        }

        // In UI mode the credits are part of the frame: a full redraw paints them with everything else.
        DrawDosChrome(force: true);
    }

    static void Part(int n, string name, string note)
    {
        CurrentScene = n switch
        {
            1 => Scene.Intro,
            2 => Scene.Heart,
            3 => Scene.Talk,
            4 => Scene.Sweep,
            5 => Scene.Sing,
            6 => Scene.Beat,
            7 => Scene.Talk,
            8 => Scene.Say,
            _ => Scene.Talk
        };
        if (!UiActive)
        {
            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.Write($"\n [{n:00}/{Parts:00}] {name}");
            Console.ResetColor();
            if (note.Length > 0) Console.Write("  " + Clean(note));
            Console.WriteLine();
            return;
        }

        CurrentPartLabel = $"[{n:00}/{Parts:00}] {name}";
        CurrentPartNote = note;
        LastCaption = null;
        RefreshDosStage(forceRedraw: true);
    }

    static void StartKeys()
    {
        var t = new Thread(() =>
        {
            int tick = 0;
            while (!Stop)
            {
                try
                {
                    // Repairs the frame after any resize (and retries a frame that failed half way).
                    if (UiActive && (++tick % 3 == 0)) DrawDosChrome(force: false);

                    if (KeysEnabled && Console.KeyAvailable)
                    {
                        var k = Console.ReadKey(true).Key;
                        if (k == ConsoleKey.Q || k == ConsoleKey.Escape) { Quit = true; SystemSpeakerUtility.StopRequested = true; }
                        else if (k == ConsoleKey.Spacebar) SystemSpeakerUtility.StopRequested = true;
                    }
                }
                catch { }
                Thread.Sleep(50);
            }
        })
        { IsBackground = true };
        t.Start();
    }

    // ---------------------------------------------------------------- live visuals
    // Drawn by their own thread into an 8-row area of the DOS window, in the same colours as the rest of the UI.
    // Everything is derived from what is actually playing: the PCM buffer and the time since it started.

    static void StartAnim()
    {
        var t = new Thread(() =>
        {
            while (!Stop)
            {
                try { if (UiActive) TickViz(); } catch { }
                Thread.Sleep(40);
            }
        })
        { IsBackground = true };
        t.Start();
    }

    static void TickViz()
    {
        lock (UiLock)
        {
            if (!UiActive) return;
            try
            {
                int w = Console.WindowWidth, h = Console.WindowHeight;
                if (w != LastWinW || h != LastWinH) return;     // frame is stale: the chrome redraw comes first
                var L = new Layout(w, h);
                if (!L.HasViz) return;

                BuildViz(L);
                bool wrote = FlushViz(L);
                if (wrote && InputActive) DrawPromptRow(L);     // the cursor belongs on the prompt row
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException || ex is IOException || ex is InvalidOperationException)
            {
                LastWinW = -1;
                LastWinH = -1;
            }
        }
    }

    static void BuildViz(Layout L)
    {
        VizW = L.VizW;
        VClear();
        double t = ClockNow, pos = PlayPos();
        DrawWindow(VizW + 4);
        switch (CurrentScene)
        {
            case Scene.Intro: VizIntro(t); break;
            case Scene.Heart: VizHeart(pos); break;
            case Scene.Sweep: VizSweep(t, pos); break;
            case Scene.Sing: VizSing(pos); break;
            case Scene.Beat: VizBeat(pos); break;
            case Scene.Say: VizTalk(pos, "SAY ANYTHING", "type a line below, then press return"); break;
            case Scene.Credits: VizCredits(pos); break;
            default: VizTalk(pos, "SPEAKING", ""); break;
        }
        DrawCaptionStrip(t);
    }

    // ---- the 3D step window: bevelled edges (light top/left, dark bottom/right), title bar and a drop shadow

    static void WPut(int c, int r, char ch, ConsoleColor fg, ConsoleColor bg)
    {
        if (c < 0 || r < 0 || c >= WinMaxW || r >= WinRows) return;
        VizBuf[r * WinMaxW + c] = new VCell { Ch = ch, Fg = fg, Bg = bg };
    }

    static void WText(int c, int r, string s, ConsoleColor fg, ConsoleColor bg)
    {
        foreach (char ch in s) WPut(c++, r, ch, fg, bg);
    }

    static void DrawWindow(int ww)
    {
        const ConsoleColor hi = ConsoleColor.White, lo = ConsoleColor.DarkGray, face = ConsoleColor.Gray;

        for (int r = 1; r <= 11; r++)
            for (int c = 1; c <= ww - 2; c++) WPut(c, r, ' ', ConsoleColor.Gray, VBg);

        for (int c = 0; c < ww; c++) { WPut(c, 0, '═', hi, face); WPut(c, 12, '═', lo, face); }
        WPut(0, 0, '╔', hi, face); WPut(ww - 1, 0, '╗', lo, face);
        WPut(0, 12, '╚', lo, face); WPut(ww - 1, 12, '╝', lo, face);
        for (int r = 1; r <= 11; r++) { WPut(0, r, '║', hi, face); WPut(ww - 1, r, '║', lo, face); }

        // divider between the visual and the caption strip
        WPut(0, 9, '╟', hi, face); WPut(ww - 1, 9, '╢', lo, face);
        for (int c = 1; c <= ww - 2; c++) WPut(c, 9, '─', ConsoleColor.DarkCyan, VBg);

        // drop shadow: two columns on the right, one row at the bottom
        for (int c = 2; c < ww + 2; c++) WPut(c, 13, ' ', ConsoleColor.Gray, ConsoleColor.Black);
        for (int r = 1; r <= 13; r++) { WPut(ww, r, ' ', ConsoleColor.Gray, ConsoleColor.Black); WPut(ww + 1, r, ' ', ConsoleColor.Gray, ConsoleColor.Black); }

        // title bar: the step, and its note on the right
        string label = " " + Clean(CurrentPartLabel) + " ";
        WText(2, 0, "[■]", ConsoleColor.Black, face);
        WText(6, 0, label, ConsoleColor.Black, face);
        string note = Clean(CurrentPartNote);
        int room = ww - 3 - (6 + label.Length) - 1;
        if (note.Length > 0 && room >= 8)
        {
            string n = " " + (note.Length > room - 2 ? note[..(room - 2)] : note) + " ";
            WText(ww - 2 - n.Length, 0, n, ConsoleColor.DarkBlue, face);
        }
    }

    // ---- caption strip: karaoke-style, letters light up as they are spoken

    static void SetCaption(string text, float[] speech, double start)
    {
        const double bin = 0.01;
        int bs = Math.Max(1, (int)(Rate * bin));
        int nb = speech.Length / bs + 1;
        var cum = new double[nb + 1];
        for (int b = 0; b < nb; b++)
        {
            int a = b * bs, z = Math.Min(speech.Length, a + bs);
            double sum = 0;
            for (int i = a; i < z; i++) sum += speech[i] * speech[i];
            double rms = z > a ? Math.Sqrt(sum / (z - a)) : 0;
            cum[b + 1] = cum[b] + Math.Max(0, rms - 0.03);       // silence adds nothing: the letters wait too
        }

        var w = new double[text.Length + 1];
        for (int k = 0; k < text.Length; k++)
        {
            char c = text[k];
            w[k + 1] = w[k] + (char.IsLetterOrDigit(c) ? 1.0 : c == ' ' ? 0.25 : 0.5);
        }

        CapLive = false;
        LastCaption = text;
        CapCum = cum;
        CapW = w;
        CapStart = start;
        CapLive = true;
    }

    static double PlayElapsed() => Playing ? (Stopwatch.GetTimestamp() - PlayT0) / (double)Stopwatch.Frequency : -1;

    /// How many letters of the caption have been spoken by now.
    static int CaptionShown(double elapsed)
    {
        string? text = LastCaption;
        if (string.IsNullOrEmpty(text)) return 0;
        var cum = CapCum; var w = CapW;
        if (!CapLive || cum == null || w == null) return text.Length;      // finished: show it all
        if (elapsed < 0) return 0;

        double p = elapsed - CapStart;
        if (p <= 0) return 0;
        double total = cum[^1];
        if (total <= 0) return text.Length;

        double b = p / 0.01;
        int i = (int)b;
        double f = i >= cum.Length - 1 ? 1 : (cum[i] + (cum[i + 1] - cum[i]) * (b - i)) / total;
        if (f >= 0.999) return text.Length;

        double target = f * w[^1] + 1e-9;
        int n = 0;
        while (n < text.Length && w[n + 1] <= target) n++;
        return n;
    }

    static List<(int s, int e)> Wrap(string t, int width)
    {
        var r = new List<(int, int)>();
        int s = 0;
        while (s < t.Length)
        {
            while (s < t.Length && t[s] == ' ') s++;
            if (s >= t.Length) break;
            int e = Math.Min(t.Length, s + width);
            if (e < t.Length && t[e] != ' ')
            {
                int sp = t.LastIndexOf(' ', e - 1);
                if (sp > s) e = sp;
            }
            r.Add((s, e));
            s = e;
        }
        return r;
    }

    static void DrawCaptionStrip(double t)
    {
        int width = VizW;
        void Put(int x, int row, char ch, ConsoleColor fg, ConsoleColor bg = VBg) => WPut(2 + x, 10 + row, ch, fg, bg);
        void Line(int row, string text, ConsoleColor fg) { for (int i = 0; i < text.Length && i < width; i++) Put(i, row, text[i], fg); }

        // Say anything: the line being typed lives in the window too.
        if (CurrentScene == Scene.Say && InputActive)
        {
            Line(0, "try [TAB to fill]: " + Clean(CurrentPlaceholder), ConsoleColor.Gray);
            string txt = Clean(InputBuffer.ToString());
            int room = Math.Max(1, width - 4);
            if (txt.Length > room) txt = txt[^room..];
            Line(1, "> " + txt, ConsoleColor.White);
            if (txt.Length == 0 && !string.IsNullOrEmpty(CurrentPlaceholder))
            {
                string ph = Clean(CurrentPlaceholder);
                if (ph.Length > room) ph = ph[..room];
                for (int i = 0; i < ph.Length && 2 + i < width; i++)
                    Put(2 + i, 1, ph[i], ConsoleColor.DarkGray);
            }
            Put(2 + txt.Length, 1, (int)(t * 2.5) % 2 == 0 ? '_' : ' ', ConsoleColor.Yellow);
            return;
        }

        string? cap = LastCaption;
        if (string.IsNullOrEmpty(cap))
        {
            string info = CurrentScene switch
            {
                Scene.Intro => "getting everything ready...",
                Scene.Heart => "no words yet, only a heartbeat",
                Scene.Sweep => "a pure tone rising from 100 Hz to 3 kHz",
                Scene.Sing => "one voice, one speaker, and a hook",
                Scene.Beat => "drums, bass and a rap, mixed into one PWM stream",
                Scene.Credits => "",
                _ => ""
            };
            Line(0, info, ConsoleColor.DarkGray);
            return;
        }

        int shown = CaptionShown(PlayElapsed());
        var lines = Wrap(cap, width);
        int cur = 0;
        for (int li = 0; li < lines.Count; li++) if (Math.Max(0, shown - 1) >= lines[li].s) cur = li;
        int first = Math.Min(Math.Max(0, cur - 1), Math.Max(0, lines.Count - 2));

        for (int r = 0; r < 2; r++)
        {
            int li = first + r;
            if (li >= lines.Count) break;
            var (s0, e0) = lines[li];
            for (int k = s0; k < e0; k++)
            {
                bool spoken = k < shown;
                bool head = CapLive && k == shown - 1 && cap[k] != ' ';
                Put(k - s0, r, cap[k], head ? ConsoleColor.Black : spoken ? ConsoleColor.White : ConsoleColor.DarkGray,
                    head ? ConsoleColor.Cyan : VBg);
            }
        }
    }

    /// Writes only the cells that changed since the last frame.
    static bool FlushViz(Layout L)
    {
        int cols = VizW + 6;
        bool full = VizShown == null;
        VizShown ??= new VCell[VizBuf.Length];
        bool wrote = false, hidden = false;

        for (int y = 0; y < WinRows; y++)
        {
            int x = 0;
            while (x < cols)
            {
                int i = y * WinMaxW + x;
                if (!full && SameCell(VizBuf[i], VizShown[i])) { x++; continue; }

                var c = VizBuf[i];
                var sb = new StringBuilder();
                int x0 = x;
                while (x < cols)
                {
                    int j = y * WinMaxW + x;
                    var d = VizBuf[j];
                    if (d.Fg != c.Fg || d.Bg != c.Bg) break;
                    if (!full && SameCell(d, VizShown[j])) break;
                    sb.Append(d.Ch);
                    VizShown[j] = d;
                    x++;
                }

                if (!hidden && InputActive) { SetCursorVisible(false); hidden = true; }
                Console.SetCursorPosition(L.WinLeft + x0, L.WinTop + y);
                Console.ForegroundColor = c.Fg;
                Console.BackgroundColor = c.Bg;
                Console.Write(sb.ToString());
                wrote = true;
            }
        }
        return wrote;
    }

    static bool SameCell(VCell a, VCell b) => a.Ch == b.Ch && a.Fg == b.Fg && a.Bg == b.Bg;

    static void VClear()
    {
        var blank = new VCell { Ch = ' ', Fg = ConsoleColor.Gray, Bg = FrameBg };
        for (int i = 0; i < VizBuf.Length; i++) VizBuf[i] = blank;
    }

    static void VPut(int x, int y, char ch, ConsoleColor fg, ConsoleColor bg = VBg)
    {
        if (x < 0 || y < 0 || x >= VizW || y >= VizRows) return;
        VizBuf[(y + 1) * WinMaxW + x + 2] = new VCell { Ch = ch, Fg = fg, Bg = bg };
    }

    static void VText(int x, int y, string s, ConsoleColor fg, ConsoleColor bg = VBg)
    {
        foreach (char c in s) VPut(x++, y, c, fg, bg);
    }

    static void VCenter(int y, string s, ConsoleColor fg)
    {
        if (s.Length > VizW) s = s[..VizW];
        VText(Math.Max(0, (VizW - s.Length) / 2), y, s, fg);
    }

    static void VDots(int y, string label, string value, int width)
    {
        string d = label + " " + new string('.', Math.Max(1, width - label.Length - value.Length - 2)) + " ";
        VText(2, y, d, ConsoleColor.Gray);
        VText(2 + d.Length, y, value, ConsoleColor.White);
    }

    static string VBar(double v, int width)
    {
        int inner = width - 2, fill = (int)(Math.Clamp(v, 0, 1) * inner);
        return "[" + new string('=', Math.Max(0, fill - 1)) + (fill > 0 ? ">" : "") + new string(' ', inner - fill) + "]";
    }

    static string Typed(string s, double since, double cps, double t) =>
        s[..Math.Clamp((int)((t - since) * cps), 0, s.Length)];

    // ---- what is playing

    static double PlayPos()
    {
        if (!Playing) return -1;
        double p = (Stopwatch.GetTimestamp() - PlayT0) / (double)Stopwatch.Frequency;
        return p > PlayDur + 0.05 ? -1 : p;
    }

    static int PosIndex(float[] pcm, double pos) => Math.Clamp((int)(pos * Rate), 0, Math.Max(0, pcm.Length - 1));

    static double Rms(float[] pcm, int end, int n)
    {
        int s = Math.Max(0, end - n), c = 0;
        double sum = 0;
        for (int i = s; i <= end && i < pcm.Length; i++) { sum += pcm[i] * pcm[i]; c++; }
        return c == 0 ? 0 : Math.Sqrt(sum / c);
    }

    /// Rough pitch from zero crossings over the last 40 ms (good enough for a readout).
    static double CrossingPitch(float[] pcm, int end)
    {
        int n = (int)(Rate * 0.04), s = Math.Max(1, end - n), zc = 0;
        for (int i = s; i <= end && i < pcm.Length; i++)
            if ((pcm[i] >= 0) != (pcm[i - 1] >= 0)) zc++;
        return zc / 2.0 / (n / (double)Rate);
    }

    static int AmpUnit(float v, int units) =>
        Math.Clamp((int)Math.Round((1 - (Math.Clamp(v, -1f, 1f) + 1) / 2) * (units - 1)), 0, units - 1);

    /// Oscilloscope: the last 30 ms of the real PCM, one column per slice, half-block resolution.
    static void VScope(float[]? pcm, double pos, int y0, int rows, ConsoleColor color)
    {
        int units = rows * 2;
        bool have = pcm != null && pos >= 0 && pcm.Length > 0;
        int end = have ? PosIndex(pcm!, pos) : 0;
        int n = Math.Max(VizW, (int)(Rate * 0.03));
        for (int c = 0; c < VizW; c++)
        {
            float mn = 0, mx = 0;
            if (have)
            {
                int a = end - n + c * n / VizW, b = end - n + (c + 1) * n / VizW;
                mn = float.MaxValue; mx = float.MinValue;
                for (int i = a; i <= b; i++)
                {
                    float v = i >= 0 && i < pcm!.Length ? pcm[i] : 0;
                    mn = Math.Min(mn, v); mx = Math.Max(mx, v);
                }
            }
            int u0 = AmpUnit(mx, units), u1 = AmpUnit(mn, units);
            for (int r = 0; r < rows; r++)
            {
                bool up = u0 <= 2 * r && 2 * r <= u1, lo = u0 <= 2 * r + 1 && 2 * r + 1 <= u1;
                char ch = up && lo ? '█' : up ? '▀' : lo ? '▄' : ' ';
                if (ch != ' ') VPut(c, y0 + r, ch, have ? color : ConsoleColor.DarkCyan);
            }
        }
    }

    /// Spectrum of the last 256 samples (Goertzel on log-spaced frequencies), with a falling peak.
    static void UpdateSpectrum(float[]? pcm, double pos)
    {
        const int N = 256;
        var hann = Hann ??= Enumerable.Range(0, N).Select(i => (float)(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (N - 1)))).ToArray();
        bool have = pcm != null && pos >= 0 && pcm.Length > 0;
        double fmax = Math.Min(3800.0, Rate / 2.0 * 0.95);
        int end = have ? PosIndex(pcm!, pos) : 0;
        var win = new float[N];
        if (have)
            for (int i = 0; i < N; i++) { int k = end - N + 1 + i; win[i] = (k >= 0 && k < pcm!.Length ? pcm[k] : 0) * hann[i]; }

        for (int c = 0; c < VizW; c++)
        {
            float v = 0;
            if (have)
            {
                double f = 100 * Math.Pow(fmax / 100.0, c / (double)(VizW - 1));
                double coeff = 2 * Math.Cos(2 * Math.PI * f / Rate), s1 = 0, s2 = 0;
                for (int i = 0; i < N; i++) { double s0 = win[i] + coeff * s1 - s2; s2 = s1; s1 = s0; }
                double power = s1 * s1 + s2 * s2 - coeff * s1 * s2;
                double a = 4 * Math.Sqrt(Math.Max(0, power)) / N;
                v = (float)Math.Min(1, Math.Sqrt(a) * 1.4);
            }
            SpecSm[c] = Math.Max(v, SpecSm[c] * 0.82f);
        }
    }

    // ---- scenes

    static void VizIntro(double t)
    {
        double since = t - ShowStart;
        int dotWidth = Math.Min(78, Math.Max(20, VizW - 4));
        VText(1, 0, @"C:\>", ConsoleColor.Gray);
        VText(5, 0, Typed("nospeaker-windows.exe", ShowStart, 25, t), ConsoleColor.White);
        if (since > 0.6) VDots(2, "opening the PC speaker (port 0x61, PawnIO)", "ok", dotWidth);
        if (since > 1.1)
        {
            if (LoadDone < LoadTotal)
            {
                int width = Math.Min(36, Math.Max(16, VizW / 3)), fill = width * LoadDone / LoadTotal;
                string bar = new string('=', Math.Max(0, fill - 1)) + (fill > 0 ? ">" : "") + new string(' ', width - fill);
                string spin = new[] { "|", "/", "-", "\\" }[(int)(t * 10) % 4];
                string status = $"preparing the voice [{bar}] {LoadDone}/{LoadTotal} {spin}";
                if (status.Length > VizW - 2) status = status[..(VizW - 2)];
                VText(2, 3, status, ConsoleColor.Cyan);
            }
            else
            {
                VDots(3, "preparing the voice", "ready", dotWidth);
            }
        }
        VCenter(6, "this plays through the motherboard buzzer", ConsoleColor.Gray);
        VCenter(7, "mute your PC speakers: you won't need them", ConsoleColor.Yellow);
    }

    static double HeartPulse(double pos)
    {
        if (pos < 0) return 0;
        double ph = pos % 1.14, v = 0;
        foreach (var (start, amp) in new[] { (0.0, 1.0), (0.28, 0.7) })
            if (ph >= start) v = Math.Max(v, amp * Math.Max(0, 1 - (ph - start) / 0.35));
        return v;
    }

    static void VizHeart(double pos)
    {
        string[] art = { ",d88b.d88b,", "88888888888", "`Y8888888Y'", "  `Y888Y'", "    `Y'" };
        double pulse = HeartPulse(pos);
        var col = pulse > 0.75 ? ConsoleColor.White : pulse > 0.45 ? ConsoleColor.Cyan : pulse > 0.15 ? ConsoleColor.DarkCyan : ConsoleColor.DarkGray;
        int x = (VizW - 11) / 2;
        for (int i = 0; i < art.Length; i++) VText(x, 1 + i, art[i], col);
        if (pulse > 0.5 && x >= 4 && x + 15 <= VizW)
        {
            VText(x - 4, 3, "( (", ConsoleColor.Cyan);
            VText(x + 12, 3, ") )", ConsoleColor.Cyan);
        }
        VCenter(7, "waking up the motherboard", pulse > 0.3 ? ConsoleColor.White : ConsoleColor.Gray);
    }

    static int XForHz(double f) =>
        2 + (int)(Math.Log(Math.Clamp(f, 100, 3000) / 100) / Math.Log(30) * Math.Max(1, VizW - 4));

    static void VizSweep(double t, double pos)
    {
        double f = pos >= 0 ? 100 * Math.Pow(30, Math.Min(1, pos / SweepSeconds)) : 0;
        string big = string.Join(' ', ((f > 0 ? (int)f : 100).ToString() + " Hz").ToCharArray());
        VCenter(0, big, ConsoleColor.Yellow);

        // A live wave: more cycles as the pitch climbs.
        double cycles = 1 + 26 * Math.Log(Math.Max(100, f) / 100) / Math.Log(30);
        for (int x = 0; x < VizW; x++)
        {
            if (f <= 0) { VPut(x, 3, '-', ConsoleColor.DarkGray); continue; }
            double v = Math.Sin(2 * Math.PI * cycles * x / Math.Max(1, VizW) - t * 12);
            int row = Math.Clamp((int)((1 - v) / 2 * 2.99), 0, 2);
            VPut(x, 2 + row, '*', (x / 3 + (int)(t * 10)) % 6 < 3 ? ConsoleColor.Cyan : ConsoleColor.White);
        }

        // Ruler, 100 Hz to 3 kHz (log), with a marker.
        for (int x = 2; x < VizW - 2; x++) VPut(x, 6, '-', ConsoleColor.DarkGray);
        foreach (var (mark, name) in new[] { (100.0, "100"), (250.0, "250"), (500.0, "500"), (1000.0, "1k"), (2000.0, "2k"), (3000.0, "3k") })
        {
            int x = XForHz(mark);
            VPut(x, 6, '+', ConsoleColor.Gray);
            VText(Math.Clamp(x - name.Length / 2, 0, Math.Max(0, VizW - name.Length)), 7, name, ConsoleColor.Gray);
        }
        if (f > 0) VPut(XForHz(f), 5, 'v', ConsoleColor.White);
    }

    static string? NoteAt(double t)
    {
        foreach (var n in MelodyNotes)
            if (t >= n.Start && t < n.Start + n.Sounding) return n.Name;
        return null;
    }

    static void VizSing(double pos)
    {
        int x0 = 4, cols = Math.Max(20, VizW - 16);
        string? now = pos >= 0 ? NoteAt(pos) : null;
        for (int i = 0; i < RollNotes.Length; i++)
        {
            bool cur = now == RollNotes[i];
            VText(0, i, RollNotes[i], cur ? ConsoleColor.White : ConsoleColor.Gray);
            for (int x = x0; x < x0 + cols && x < VizW; x++) VPut(x, i, '·', ConsoleColor.DarkGray);
        }

        if (pos >= 0)
        {
            for (int k = 0; k < cols && x0 + k < VizW; k++)
            {
                double tq = pos - (cols - 1 - k) * 0.06;
                if (tq < 0) continue;
                int row = Array.IndexOf(RollNotes, NoteAt(tq));
                if (row < 0) continue;
                bool head = k == cols - 1;
                VPut(x0 + k, row, head ? 'o' : '=', head ? ConsoleColor.White : ConsoleColor.Cyan);
            }
        }

        if (now != null && x0 + cols + 2 < VizW)
        {
            string noteTag = "» " + now;
            string hzTag = $"{Hz(now, -1),4:0}hz";
            int infoX = x0 + cols + 2;
            VText(infoX, 1, noteTag.Length > VizW - infoX ? noteTag[..(VizW - infoX)] : noteTag, ConsoleColor.White);
            VText(infoX, 2, hzTag.Length > VizW - infoX ? hzTag[..(VizW - infoX)] : hzTag, ConsoleColor.Gray);
        }
        VCenter(7, "an original hook · vibrato on the long notes", ConsoleColor.Gray);
    }

    static void VizBeat(double pos)
    {
        double s16 = 15.0 / GrooveBpm;
        int step = pos >= 0 ? (int)(pos / s16) : -1;
        string[] names = { "KICK", "SNARE", "HAT" };
        string[] pats = { KickPat, SnarePat, HatPat };
        int padW = Math.Max(8, (VizW - 4) / 3);

        for (int p = 0; p < 3; p++)
        {
            bool hot = false;
            if (pos >= 0)
                for (int back = 0; back < 2; back++)
                {
                    int j = step - back;
                    if (j >= 0 && pats[p][j % 16] != '.' && pos - j * s16 < 0.13) hot = true;
                }

            int x0 = p * (padW + 2);
            var fg = hot ? ConsoleColor.Black : ConsoleColor.DarkCyan;
            var bg = hot ? ConsoleColor.Cyan : VBg;
            for (int y = 0; y < 3; y++)
                for (int x = 0; x < padW && x0 + x < VizW; x++)
                {
                    bool eY = y == 0 || y == 2, eX = x == 0 || x == padW - 1;
                    char ch = eY && eX ? (y == 0 ? (x == 0 ? '┌' : '┐') : (x == 0 ? '└' : '┘'))
                            : eY ? '─' : eX ? '│' : ' ';
                    VPut(x0 + x, y, ch, fg, bg);
                }
            if (x0 < VizW)
            {
                string label = names[p];
                int lx = x0 + Math.Max(0, (padW - label.Length) / 2);
                if (lx < VizW)
                    VText(lx, 1, label.Length > VizW - lx ? label[..(VizW - lx)] : label, hot ? ConsoleColor.Black : ConsoleColor.White, bg);
            }
        }

        // Step sequencer: the playhead moves through the 16 steps of each lane.
        int stepW = Math.Clamp((VizW - 8) / 16, 3, 5);
        for (int lane = 0; lane < 3; lane++)
        {
            VText(1, 4 + lane, "KSH"[lane].ToString(), ConsoleColor.Yellow);
            for (int sIdx = 0; sIdx < 16; sIdx++)
            {
                int sx = 5 + sIdx * stepW;
                if (sx >= VizW) break;
                bool filled = pats[lane][sIdx] != '.';
                bool isStep = step >= 0 && sIdx == step % 16;
                var fg = isStep ? ConsoleColor.Black : filled ? ConsoleColor.White : ConsoleColor.DarkGray;
                var bg = isStep ? (filled ? ConsoleColor.Cyan : ConsoleColor.Gray) : VBg;
                string cell = filled ? " x " : " . ";
                if (cell.Length > VizW - sx) cell = cell[..(VizW - sx)];
                VText(sx, 4 + lane, cell, fg, bg);
            }
        }

        int bar = step >= 0 ? Math.Min(GrooveBars - 1, step / 16) : 0;
        string info = $"{GrooveBpm:0} bpm · bar {bar + 1}/{GrooveBars}" + (step >= 0 && bar >= GrooveRapBar ? " · RAP" : "") + " · kick, snare, hats and bass from one speaker";
        VCenter(7, info, ConsoleColor.Gray);
    }

    static void VizTalk(double pos, string title, string idleHint)
    {
        var pcm = PlayPcm;
        bool on = pos >= 0 && pcm != null && pcm.Length > 0;
        int end = on ? PosIndex(pcm!, pos) : 0;
        double rms = on ? Rms(pcm!, end, (int)(Rate * 0.03)) : 0;
        double pitch = on && rms > 0.05 ? CrossingPitch(pcm!, end) : 0;

        string right = "level " + VBar(rms * 1.6, 14) + " " + (pitch > 0 ? $"~{pitch,4:0} hz" : "     -   ");
        string prefix = "» " + title;
        string hint = (!on && idleHint.Length > 0) ? "  " + idleHint : "";
        int room = Math.Max(0, VizW - right.Length - 2);
        string left = prefix.Length + hint.Length <= room
            ? prefix + hint
            : (prefix + hint)[..room];

        VText(0, 0, left, on ? ConsoleColor.Yellow : ConsoleColor.Gray);
        VText(Math.Max(left.Length + 1, VizW - right.Length), 0, right, on ? ConsoleColor.White : ConsoleColor.DarkGray);

        VScope(pcm, pos, 1, 3, ConsoleColor.Cyan);

        UpdateSpectrum(pcm, pos);
        for (int c = 0; c < VizW; c++)
        {
            int u = (int)(SpecSm[c] * 6 + 0.5);
            if (u == 0) { VPut(c, 6, '.', ConsoleColor.DarkGray); continue; }
            for (int r = 0; r < 3; r++)
            {
                char ch = u >= 2 * (r + 1) ? '█' : u == 2 * r + 1 ? '▄' : ' ';
                if (ch != ' ') VPut(c, 6 - r, ch, r == 0 ? ConsoleColor.DarkCyan : r == 1 ? ConsoleColor.Cyan : ConsoleColor.White);
            }
        }

        double fmax = Math.Min(3800.0, Rate / 2.0 * 0.95);
        int xk = (int)(Math.Log(10) / Math.Log(fmax / 100.0) * Math.Max(1, VizW - 1));
        VText(0, 7, "100", ConsoleColor.Gray);
        VText(Math.Max(4, xk - 1), 7, "1k", ConsoleColor.Gray);
        string top = (fmax / 1000).ToString("0.#") + "k";
        VText(Math.Max(0, VizW - top.Length), 7, top, ConsoleColor.Gray);
    }

    static void VizCredits(double pos)
    {
        string[] lines =
        {
            "Developed by  : GeniusPilot2016, which is developer of NeoBleeper",
            "Aim           : Mockup of https://github.com/os6/nospeaker",
            "Audio & Synth : 8-bit PCM via PWM (port 0x61)",
            "Voice Engine  : Windows System.Speech",
            "Kernel Bridge : PawnIO (PcSpeaker module)"
        };
        for (int i = 0; i < lines.Length; i++)
            VText(2, i, lines[i].Length > VizW - 2 ? lines[i][..(VizW - 2)] : lines[i], i % 2 == 0 ? ConsoleColor.White : ConsoleColor.Cyan);
        VScope(PlayPcm, pos, 5, 3, ConsoleColor.Cyan);
    }

    static void Pause(double s)
    {
        var end = Stopwatch.StartNew();
        while (end.Elapsed.TotalSeconds < s && !Quit) Thread.Sleep(10);
    }

    // ---------------------------------------------------------------- playback

    /// Plays PCM on the speaker. The caption is revealed from the playback position and the speech's own loudness,
    /// so the letters follow what is actually being said. `speech`/`speechStart` say where the spoken line sits
    /// inside a mix (the rap starts one bar into the groove).
    static void Play(float[] pcm, string? caption = null, float[]? speech = null, double speechStart = 0)
    {
        if (Quit || pcm.Length == 0) return;
        var bytes = ToPcm8(pcm);
        TotalSamples += bytes.Length;

        if (!string.IsNullOrEmpty(caption)) SetCaption(caption, speech ?? pcm, speech == null ? 0 : speechStart);

        PlayPcm = pcm;
        PlayDur = pcm.Length / (double)Rate;
        PlayT0 = Stopwatch.GetTimestamp();
        Playing = true;
        var task = Task.Run(() => SystemSpeakerUtility.PlayPCMSoundAsPWM(bytes, PlayRate));

        if (!string.IsNullOrEmpty(caption) && !UiActive)
        {
            // Plain console: same sync, printed as it is spoken.
            Console.Write("   “");
            int shown = 0;
            while (!task.IsCompleted)
            {
                int n = CaptionShown(PlayElapsed());
                if (n > shown) { Console.Write(Clean(caption[shown..n])); shown = n; }
                Thread.Sleep(10);
            }
            if (shown < caption.Length) Console.Write(Clean(caption[shown..]));
            Console.WriteLine("”");
        }

        try { task.Wait(); }
        catch (AggregateException ex) { throw ex.InnerException ?? ex; }
        finally { Playing = false; CapLive = false; }
    }

    /// The player can't be faster than its IOCTL round trips. Measure how long a known-length buffer really takes
    /// and shorten the PWM period by the overhead, so pitch and tempo come out about right.
    static void Calibrate()
    {
        const int n = 2000;
        var test = new byte[n];
        Array.Fill(test, (byte)128);
        var sw = Stopwatch.StartNew();
        SystemSpeakerUtility.PlayPCMSoundAsPWM(test, Rate);
        double actualUs = sw.Elapsed.TotalMilliseconds * 1000.0 / n;
        double wantUs = 1_000_000.0 / Rate;
        double adj = wantUs - Math.Max(0, actualUs - wantUs);
        if (adj < 30) adj = 30;
        PlayRate = (int)Math.Clamp(1_000_000.0 / adj, Rate, Rate * 4);
    }

    static byte[] ToPcm8(float[] x)
    {
        var b = new byte[x.Length];
        for (int i = 0; i < x.Length; i++)
            b[i] = (byte)Math.Round(128 + 127 * Math.Clamp(x[i], -1f, 1f));
        return b;
    }

    // ---------------------------------------------------------------- speech

    static float[] RenderSpeech(string text)
    {
        using var synth = new SpeechSynthesizer();
        if (VoiceName != null)
        {
            try { synth.SelectVoice(VoiceName); }
            catch { Console.Error.WriteLine($"  There's no voice called \"{VoiceName}\". Using the default."); }
        }
        using var ms = new MemoryStream();
        synth.SetOutputToAudioStream(ms, new SpeechAudioFormatInfo(Rate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        synth.Speak(text);

        var raw = ms.ToArray();
        int n = raw.Length / 2;
        var x = new float[n];
        for (int i = 0; i < n; i++) x[i] = BitConverter.ToInt16(raw, i * 2) / 32768f;

        // Pre-emphasis: a 1-bit speaker has almost no high end, and consonants live there.
        float prev = 0;
        for (int i = 0; i < n; i++) { float cur = x[i]; x[i] = cur - 0.6f * prev; prev = cur; }

        Normalize(x);

        // Trim leading/trailing silence.
        int a = 0, z = n - 1;
        while (a < n && Math.Abs(x[a]) < 0.02f) a++;
        while (z > a && Math.Abs(x[z]) < 0.02f) z--;
        if (z <= a) return Array.Empty<float>();
        var y = new float[z - a + 1];
        Array.Copy(x, a, y, 0, y.Length);

        // Compand: lifts quiet detail, which a PWM duty cycle would otherwise lose.
        for (int i = 0; i < y.Length; i++) y[i] = MathF.Sign(y[i]) * MathF.Pow(Math.Abs(y[i]), 0.7f);
        return y;
    }

    static void Normalize(float[] x, float target = 0.95f)
    {
        float peak = 1e-6f;
        foreach (var v in x) peak = Math.Max(peak, Math.Abs(v));
        float g = target / peak;
        for (int i = 0; i < x.Length; i++) x[i] *= g;
    }

    // ---------------------------------------------------------------- synthesis

    static float[] Silence(double s) => new float[(int)(s * Rate)];

    static float[] Concat(params float[][] parts)
    {
        var o = new float[parts.Sum(p => p.Length)];
        int k = 0;
        foreach (var p in parts) { Array.Copy(p, 0, o, k, p.Length); k += p.Length; }
        return o;
    }

    static float[] Gain(float[] x, double g) { var o = new float[x.Length]; for (int i = 0; i < x.Length; i++) o[i] = (float)(x[i] * g); return o; }

    static float[] Voice(double seconds, Func<double, double> hz, Func<double, double> amp)
    {
        int n = (int)(seconds * Rate);
        var o = new float[n];
        double phase = 0;
        for (int i = 0; i < n; i++)
        {
            double t = i / (double)Rate;
            phase += hz(t) / Rate;
            o[i] = (float)(amp(t) * Math.Sin(2 * Math.PI * phase));
        }
        return o;
    }

    static double Hz(string note, int octaveShift = 0)
    {
        var names = new Dictionary<string, int> { ["C"] = -9, ["C#"] = -8, ["D"] = -7, ["D#"] = -6, ["E"] = -5, ["F"] = -4, ["F#"] = -3, ["G"] = -2, ["G#"] = -1, ["A"] = 0, ["A#"] = 1, ["B"] = 2 };
        int octave = note[^1] - '0' + octaveShift;
        int semi = names[note[..^1]];
        return 440 * Math.Pow(2, (semi + (octave - 4) * 12) / 12.0);
    }

    static float[] Thump(double amp) =>
        Voice(0.11, t => 120 + 780 * Math.Exp(-t / 0.02), t => amp * Math.Exp(-t / 0.05) * Math.Min(1, t / 0.002));

    static float[] Heartbeat()
    {
        var one = Concat(Thump(1), Silence(0.17), Thump(0.7), Silence(0.75));
        return Concat(one, one);
    }

    static float[] Sweep(double seconds) =>
        Voice(seconds, t => 100 * Math.Pow(30, t / seconds), t => 0.9);

    static float[] Melody()
    {
        // One octave lower than the Windows/8kHz tuning: at 8 kHz, a 2 kHz sine is only 4 samples per cycle.
        double beat = 60.0 / 112;
        (string, double)[] m =
        {
            ("E6", 0.5), ("G6", 0.5), ("A6", 1), ("G6", 0.5), ("E6", 0.5), ("C6", 1),
            ("E6", 0.5), ("G6", 0.5), ("A6", 0.5), ("C7", 0.5), ("A6", 1), ("G6", 1),
            ("E6", 0.5), ("C6", 0.5), ("A5", 1), ("C6", 0.5), ("E6", 0.5), ("A6", 2.5),
        };
        var phraseEnds = new HashSet<int> { 5, 11, 17 };
        var parts = new List<float[]>();
        MelodyNotes.Clear();
        double at = 0;
        for (int i = 0; i < m.Length; i++)
        {
            double f0 = Hz(m[i].Item1, -1), len = m[i].Item2 * beat;
            double sounding = phraseEnds.Contains(i) ? len * 0.86 : len;
            MelodyNotes.Add((m[i].Item1, at, len, sounding));   // for the piano roll
            at += len;
            bool last = i == m.Length - 1;
            var note = Voice(sounding,
                t => f0 * Math.Pow(2, t > 0.2 ? Math.Min(1, (t - 0.2) / 0.25) * 0.22 * Math.Sin(2 * Math.PI * 5.8 * t) / 12 : 0),
                t => (t < 0.015 ? 0.6 + 0.4 * t / 0.015 : 1.0) * (last ? Math.Max(0, 1 - t / len) : Math.Min(1, (sounding - t) / 0.01)));
            parts.Add(note);
            parts.Add(Silence(len - sounding));
        }
        return Concat(parts.ToArray());
    }

    static float[] Noise(double seconds, Func<double, double> amp, bool highpass)
    {
        int n = (int)(seconds * Rate);
        var o = new float[n];
        double prev = 0;
        for (int i = 0; i < n; i++)
        {
            double w = Rng.NextDouble() * 2 - 1;
            double v = highpass ? w - prev : w;
            prev = w;
            o[i] = (float)(v * amp(i / (double)Rate));
        }
        return o;
    }

    static void MixAt(float[] dst, float[] src, double startSec, double gain)
    {
        int s = (int)(startSec * Rate);
        for (int i = 0; i < src.Length && s + i < dst.Length; i++)
            if (s + i >= 0) dst[s + i] += (float)(src[i] * gain);
    }

    /// Drums + bass, with a rapped line entering at `rapBar` (the music ducks under the voice).
    static float[] Groove(int bars, int rapBar, float[] rap)
    {
        const double bpm = 92;
        double s16 = 15 / bpm, barLen = 16 * s16;
        string kickP = "X.........X..x..", snareP = "....X.......X...", hatP = "x.x.x.x.x.x.xxx.";
        double[] bassHz = { 55, 43.65, 65.4, 49 };
        string bassRhythm = "x.....x...x.....";

        var kick = Voice(0.15, t => 60 + 240 * Math.Exp(-t / 0.025), t => Math.Exp(-t / 0.05));
        var snare = Noise(0.16, t => Math.Exp(-t / 0.045), false);
        var hat = Noise(0.05, t => Math.Exp(-t / 0.012), true);

        int total = (int)(bars * barLen * Rate);
        var music = new float[total];

        for (int i = 0; i < bars * 16; i++)
        {
            double t = i * s16;
            char k = kickP[i % 16], s = snareP[i % 16], h = hatP[i % 16];
            if (k != '.') MixAt(music, kick, t, k == 'X' ? 0.9 : 0.6);
            if (s != '.') MixAt(music, snare, t, s == 'X' ? 0.6 : 0.4);
            if (h != '.') MixAt(music, hat, t, h == 'X' ? 0.25 : 0.15);
            if (bassRhythm[i % 16] != '.')
            {
                double f = bassHz[(i / 16) % bassHz.Length] * 2;   // up an octave: small speakers can't do 50 Hz
                MixAt(music, Voice(s16 * 3, _ => f, t2 => 0.5 * Math.Min(1, t2 / 0.01) * (0.25 + 0.75 * Math.Exp(-t2 * 7))), t, 1.0);
            }
        }

        // Duck the music while the voice is talking.
        double rapStart = rapBar * barLen;
        int a = (int)(rapStart * Rate);
        for (int i = a; i < Math.Min(total, a + rap.Length); i++) music[i] *= 0.4f;
        MixAt(music, rap, rapStart, 1.0);

        // Soft clip so the sum stays inside the PWM range.
        for (int i = 0; i < music.Length; i++) music[i] = (float)Math.Tanh(music[i] * 1.2);
        return music;
    }

    static float[] Sparkle()
    {
        var parts = new List<float[]>();
        foreach (var n in new[] { "A5", "C6", "E6", "A6", "C7" })
        {
            double f = Hz(n, -1);
            parts.Add(Voice(0.09, _ => f, t => 0.9 * Math.Min(1, (0.09 - t) / 0.01)));
        }
        parts.Add(Voice(0.6, _ => 1760, t => 0.9 * Math.Exp(-t / 0.18)));
        return Concat(parts.ToArray());
    }


    static string GetVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        var infoVersion = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        // 1. Remove the '+' Git commit hash if present
        var cleanVersion = infoVersion?.Split('+')[0] ?? asm.GetName().Version?.ToString();

        // 2. Parse as Version to check the Revision number
        if (Version.TryParse(cleanVersion, out var v))
        {
            return v.Revision > 0
                ? $"v{v.Major}.{v.Minor}.{v.Build}.{v.Revision}"
                : $"v{v.Major}.{v.Minor}.{v.Build}";
        }

        // Fallback if version includes pre-release tags (e.g., "1.0.0-beta") or is invalid
        return "v" + (cleanVersion ?? "?.?.?");
    }

    static readonly string[] ForbiddenWordReplies =
    {
        "I'm a motherboard, not a sailor.",
        "Watch your language. My circuits have standards.",
        "Beep happens. Let's keep it clean.",
        "My BIOS did not approve that message.",
        "I speak in beeps, not bad words.",
        "Error 403. Language not permitted.",
        "Even my tiny speaker has manners.",
        "Keep it clean. I'm running on low voltage.",
        "That sentence failed its POST.",
        "No speaker, no swearing, no problem."
    };

    static int LastForbiddenWordReply = -1;

    // Filter before both speech synthesis and caption/output generation.
    static string FilterUserSpeech(string text)
    {
        if (!DoesStringContainForbiddenWords(text)) return text;

        // Avoid repeating the previous response on consecutive detections.
        int index = Random.Shared.Next(ForbiddenWordReplies.Length -
            (LastForbiddenWordReply >= 0 ? 1 : 0));
        if (LastForbiddenWordReply >= 0 && index >= LastForbiddenWordReply)
            index++;
        LastForbiddenWordReply = index;
        return ForbiddenWordReplies[index];
    }

    static bool DoesStringContainForbiddenWords(string input)
    {
        var filter = new ProfanityFilter.ProfanityFilter();
        string censored = filter.CensorString(input);
        return !string.Equals(input, censored, StringComparison.OrdinalIgnoreCase);
    }
}