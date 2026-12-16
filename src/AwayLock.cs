// AwayLock - 離開座位自動鎖定螢幕
// https://opensource.org/licenses/MIT  (see LICENSE)
//
// 用一般鏡頭偵測人臉（Windows 內建 FaceDetector，不連網、不存影像）。
// 連續一段時間看不到人臉（且鍵盤滑鼠也沒動作）就鎖定電腦。
// 只用 Windows 內建的 .NET Framework 4.x 與 WinRT API，不需要安裝任何套件。
// 編譯：執行專案根目錄的 build.ps1

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.FaceAnalysis;

namespace AwayLock
{
    // ------------------------------------------------------------------
    // 讓 await 可以直接等 WinRT 的非同步作業
    // （.NET Framework 的 System.Runtime.WindowsRuntime 需要 Windows SDK 的
    //   Windows.winmd 才能編譯，這裡自己實作，就只需要系統內建的 winmd）
    // ------------------------------------------------------------------
    static class WinRtAwait
    {
        public static Task<T> AsTask<T>(Windows.Foundation.IAsyncOperation<T> op)
        {
            var tcs = new TaskCompletionSource<T>();
            op.Completed = (o, s) =>
            {
                if (s == Windows.Foundation.AsyncStatus.Completed) tcs.TrySetResult(o.GetResults());
                else if (s == Windows.Foundation.AsyncStatus.Error) tcs.TrySetException(o.ErrorCode);
                else tcs.TrySetCanceled();
            };
            return tcs.Task;
        }

        public static Task AsTask(Windows.Foundation.IAsyncAction op)
        {
            var tcs = new TaskCompletionSource<bool>();
            op.Completed = (o, s) =>
            {
                if (s == Windows.Foundation.AsyncStatus.Completed) { o.GetResults(); tcs.TrySetResult(true); }
                else if (s == Windows.Foundation.AsyncStatus.Error) tcs.TrySetException(o.ErrorCode);
                else tcs.TrySetCanceled();
            };
            return tcs.Task;
        }

        public static System.Runtime.CompilerServices.TaskAwaiter<T> GetAwaiter<T>(this Windows.Foundation.IAsyncOperation<T> op)
        {
            return AsTask(op).GetAwaiter();
        }

        public static System.Runtime.CompilerServices.TaskAwaiter GetAwaiter(this Windows.Foundation.IAsyncAction op)
        {
            return AsTask(op).GetAwaiter();
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            bool created;
            using (var mutex = new Mutex(true, "AwayLock_SingleInstance_7f3a", out created))
            {
                if (!created)
                {
                    MessageBox.Show("AwayLock 已經在執行了，請看右下角工作列的小眼睛圖示。", "AwayLock");
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                bool selfTest = args.Contains("--selftest");
                bool testMode = selfTest || args.Contains("--test");
                bool showWindow = args.Contains("--settings");
                Application.Run(new AwayLockApp(testMode, selfTest, showWindow));
            }
        }
    }

    // ------------------------------------------------------------------
    // 設定（存在 %APPDATA%\AwayLock\settings.txt，key=value）
    // ------------------------------------------------------------------
    class Settings
    {
        public int TimeoutSec = 30;
        public bool RequireIdle = true;   // 鍵盤滑鼠有動作時不鎖定

        public static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AwayLock");
        static string FilePath { get { return Path.Combine(Dir, "settings.txt"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (var raw in File.ReadAllLines(FilePath))
                {
                    var line = raw.Trim();
                    int v;
                    // 舊版設定檔只有一個數字
                    if (int.TryParse(line, out v)) { s.TimeoutSec = v; continue; }
                    var kv = line.Split(new[] { '=' }, 2);
                    if (kv.Length != 2) continue;
                    var key = kv[0].Trim(); var val = kv[1].Trim();
                    if (key == "timeout" && int.TryParse(val, out v)) s.TimeoutSec = v;
                    else if (key == "requireIdle") s.RequireIdle = val != "0" && val.ToLower() != "false";
                }
            }
            catch { }
            if (s.TimeoutSec < 5) s.TimeoutSec = 5;
            if (s.TimeoutSec > 3600) s.TimeoutSec = 3600;
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllLines(FilePath, new[] {
                    "timeout=" + TimeoutSec,
                    "requireIdle=" + (RequireIdle ? "1" : "0") });
            }
            catch { }
        }
    }

    static class Startup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "AwayLock";

        public static bool IsEnabled()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, false))
                return k != null && k.GetValue(RunName) != null;
        }

        public static void Set(bool on)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (k == null) return;
                if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\"");
                else k.DeleteValue(RunName, false);
            }
        }
    }

    static class Native
    {
        [DllImport("user32.dll")] public static extern bool LockWorkStation();
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO p);

        public static double IdleSeconds()
        {
            var l = new LASTINPUTINFO();
            l.cbSize = (uint)Marshal.SizeOf(l);
            if (!GetLastInputInfo(ref l)) return 0;
            return unchecked((uint)Environment.TickCount - l.dwTime) / 1000.0;
        }
    }

    enum State { Starting, Present, Away, Paused, SessionLocked, Error }

    // ------------------------------------------------------------------
    // 主程式：工作列圖示 + 偵測迴圈
    // ------------------------------------------------------------------
    class AwayLockApp : ApplicationContext
    {
        public readonly Settings Settings = Settings.Load();
        public readonly bool TestMode;
        bool selfTest;
        string selfTestLog;
        readonly DateTime startedAt = DateTime.Now;

        // 狀態（給設定視窗讀）
        public State State { get; private set; }
        public string StatusText { get; private set; }
        public double AwaySeconds { get; private set; }
        public int LastFaceCount { get; private set; }
        public string CameraName { get; private set; }
        public int CameraRestarts { get; private set; }
        public string Error { get; private set; }
        public bool Paused { get; private set; }
        public readonly List<string> Events = new List<string>();
        public event Action Changed;

        bool sessionLocked;
        bool busy;
        DateTime lastSeen = DateTime.Now;
        DateTime lastTick = DateTime.Now;
        DateTime nextRetry = DateTime.MinValue;
        int noFrameStreak;
        bool restartingCamera;
        string shareMode = "";

        MediaCapture capture;
        MediaFrameReader reader;
        FaceDetector detector;

        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer timer;
        readonly ToolStripMenuItem statusItem, pauseItem, startupItem;
        Icon currentIcon;
        Color iconColor = Color.Empty;
        SettingsForm form;

        public AwayLockApp(bool testMode, bool selfTest, bool showWindow)
        {
            TestMode = testMode;
            this.selfTest = selfTest;
            LastFaceCount = -1;
            CameraName = "";
            StatusText = "啟動中…";
            if (selfTest)
            {
                selfTestLog = Path.Combine(Path.GetTempPath(), "awaylock_selftest.txt");
                File.WriteAllText(selfTestLog, "");
            }

            statusItem = new ToolStripMenuItem("啟動中…") { Enabled = false };
            var openItem = new ToolStripMenuItem("開啟設定視窗", null, delegate { ShowSettings(); });
            openItem.Font = new Font(openItem.Font, FontStyle.Bold);
            pauseItem = new ToolStripMenuItem("暫停偵測", null, delegate { TogglePause(); });
            startupItem = new ToolStripMenuItem("開機時自動啟動", null, delegate { SetStartup(!Startup.IsEnabled()); });
            var exitItem = new ToolStripMenuItem("結束 AwayLock", null, delegate { ExitApp(); });

            var menu = new ContextMenuStrip();
            menu.Items.AddRange(new ToolStripItem[] {
                statusItem, new ToolStripSeparator(), openItem, pauseItem, startupItem,
                new ToolStripSeparator(), exitItem });
            menu.Opening += delegate { RefreshMenu(); };

            tray = new NotifyIcon { ContextMenuStrip = menu, Visible = true, Text = "AwayLock" };
            tray.DoubleClick += delegate { ShowSettings(); };
            SetIcon(Color.Gray);
            RefreshMenu();

            SystemEvents.SessionSwitch += OnSessionSwitch;

            timer = new System.Windows.Forms.Timer { Interval = 700 };
            timer.Tick += OnTick;
            timer.Start();

            Log("AwayLock 啟動" + (testMode ? "（測試模式）" : ""));
            if (showWindow) ShowSettings();
            else
                tray.ShowBalloonTip(4000, "AwayLock 已啟動" + (testMode ? "（測試模式，不會真的鎖定）" : ""),
                    "偵測不到你超過 " + Settings.TimeoutSec + " 秒就會鎖定螢幕。雙擊工作列的小眼睛圖示可以開啟設定。",
                    ToolTipIcon.Info);
        }

        // ---------------- 對外操作（設定視窗呼叫） ----------------
        public void ShowSettings()
        {
            if (form == null || form.IsDisposed) form = new SettingsForm(this);
            form.Show();
            if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
            form.Activate();
        }

        bool PreviewWanted { get { return form != null && !form.IsDisposed && form.Visible && form.WindowState != FormWindowState.Minimized; } }

        public void SetTimeout(int sec)
        {
            Settings.TimeoutSec = sec;
            Settings.Save();
            RaiseChanged();
        }

        public void SetRequireIdle(bool on)
        {
            Settings.RequireIdle = on;
            Settings.Save();
            RaiseChanged();
        }

        public void SetStartup(bool on)
        {
            try { Startup.Set(on); Log(on ? "已開啟開機自動啟動" : "已關閉開機自動啟動"); }
            catch (Exception ex) { Log("設定開機自動啟動失敗：" + ex.Message); }
            RefreshMenu();
            RaiseChanged();
        }

        public async void TogglePause()
        {
            Paused = !Paused;
            if (Paused)
            {
                while (busy) await Task.Delay(100);
                await StopCameraAsync();
                Log("暫停偵測");
            }
            else
            {
                lastSeen = DateTime.Now;
                nextRetry = DateTime.MinValue;
                Log("繼續偵測");
            }
            RefreshMenu();
            UpdateStatus();
        }

        public void LockNow()
        {
            Log("手動鎖定");
            if (!TestMode) Native.LockWorkStation();
        }

        // ---------------- 主迴圈 ----------------
        async void OnTick(object sender, EventArgs e)
        {
            if (busy) return;
            busy = true;
            timer.Interval = PreviewWanted ? 250 : 700;   // 設定視窗開著時，預覽畫面更新快一點
            string err = null;
            try { await TickCore(); }
            catch (Exception ex) { err = ex.Message; }
            if (err != null)
            {
                // C# 5 不能在 catch 裡 await，所以在這裡收拾
                Error = err;
                Log("錯誤：" + err);
                await StopCameraAsync();
                nextRetry = DateTime.Now.AddSeconds(10);
                UpdateStatus();
            }
            busy = false;
        }

        async Task TickCore()
        {
            if (Paused || sessionLocked) { UpdateStatus(); return; }

            if (reader == null)
            {
                if (DateTime.Now < nextRetry) { UpdateStatus(); return; }
                await StartCameraAsync();
                // 鏡頭卡住重開時不重設倒數，避免真的離開時一直鎖不了
                if (!restartingCamera) lastSeen = DateTime.Now;
                restartingCamera = false;
                lastTick = DateTime.Now;
                if (reader == null) { nextRetry = DateTime.Now.AddSeconds(10); UpdateStatus(); return; }
            }

            DateTime now = DateTime.Now;
            TimeSpan sinceLast = now - lastTick;
            lastTick = now;
            int faces = await DetectAsync(PreviewWanted);
            if (faces < 0)
            {
                // 拿不到畫面 = 不知道你在不在，這段時間不算「離開」
                lastSeen = lastSeen.Add(sinceLast + (DateTime.Now - now));
                if (lastSeen > DateTime.Now) lastSeen = DateTime.Now;
                noFrameStreak++;
                if (noFrameStreak >= 6)
                {
                    // 鏡頭停止送畫面（約 4 秒），重新開啟鏡頭
                    await StopCameraAsync();
                    noFrameStreak = 0;
                    CameraRestarts++;
                    restartingCamera = true;
                    nextRetry = DateTime.MinValue;
                    Log("鏡頭沒有畫面，自動重新開啟");
                }
                UpdateStatus();
                return;
            }
            noFrameStreak = 0;
            if (faces > 0) lastSeen = DateTime.Now;
            LastFaceCount = faces;

            double away = (DateTime.Now - lastSeen).TotalSeconds;
            double idle = Native.IdleSeconds();
            bool idleOk = !Settings.RequireIdle || idle >= Settings.TimeoutSec;
            if (away >= Settings.TimeoutSec && idleOk)
            {
                lastSeen = DateTime.Now;
                if (!TestMode)
                {
                    Log("沒看到人超過 " + Settings.TimeoutSec + " 秒，鎖定電腦");
                    Native.LockWorkStation();
                }
                else
                {
                    Log("（測試模式）本來會鎖定電腦");
                    tray.ShowBalloonTip(3000, "AwayLock 測試模式", "這時候本來會鎖定螢幕。", ToolTipIcon.Warning);
                }
            }
            UpdateStatus();
        }

        async Task<int> DetectAsync(bool wantPreview)
        {
            using (var frame = reader.TryAcquireLatestFrame())
            {
                if (frame == null || frame.VideoMediaFrame == null) return -1;
                var bmp = frame.VideoMediaFrame.SoftwareBitmap;
                if (bmp == null) return -1;

                SoftwareBitmap input = bmp;
                bool converted = false;
                if (!FaceDetector.IsBitmapPixelFormatSupported(bmp.BitmapPixelFormat))
                {
                    input = SoftwareBitmap.Convert(bmp, BitmapPixelFormat.Gray8);
                    converted = true;
                }
                try
                {
                    var found = await detector.DetectFacesAsync(input);
                    if (wantPreview && form != null && !form.IsDisposed)
                    {
                        var boxes = found.Select(f => new Rectangle((int)f.FaceBox.X, (int)f.FaceBox.Y,
                            (int)f.FaceBox.Width, (int)f.FaceBox.Height)).ToList();
                        Bitmap preview = ToBitmap(bmp);
                        if (preview != null) form.SetPreview(preview, boxes);
                    }
                    return found.Count;
                }
                finally
                {
                    if (converted) input.Dispose();
                }
            }
        }

        // SoftwareBitmap -> System.Drawing.Bitmap（只在設定視窗開著時用來顯示預覽）
        static Bitmap ToBitmap(SoftwareBitmap src)
        {
            try
            {
                using (var bgra = SoftwareBitmap.Convert(src, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore))
                {
                    int w = bgra.PixelWidth, h = bgra.PixelHeight;
                    var buf = new Windows.Storage.Streams.Buffer((uint)(w * h * 4));
                    bgra.CopyToBuffer(buf);
                    var bytes = new byte[buf.Length];
                    using (var dr = Windows.Storage.Streams.DataReader.FromBuffer(buf)) dr.ReadBytes(bytes);
                    if (bytes.Length < w * h * 4) return null;

                    var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                    var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(bytes, y * w * 4, data.Scan0 + y * data.Stride, w * 4);
                    bmp.UnlockBits(data);
                    return bmp;
                }
            }
            catch { return null; }
        }

        // ---------------- 鏡頭 ----------------
        async Task StartCameraAsync()
        {
            Error = null;
            if (!FaceDetector.IsSupported) { Error = "這台電腦不支援 Windows 人臉偵測"; return; }
            if (detector == null) detector = await FaceDetector.CreateAsync();

            var groups = await MediaFrameSourceGroup.FindAllAsync();
            // 找有彩色畫面的鏡頭（一般鏡頭，不是紅外線鏡頭，Windows Hello 照常可用）
            var candidates = groups
                .Select(g => new { Group = g, Info = g.SourceInfos.FirstOrDefault(i => i.SourceKind == MediaFrameSourceKind.Color) })
                .Where(x => x.Info != null)
                .OrderByDescending(x => x.Group.DisplayName.IndexOf("Integrated Camera", StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            if (candidates.Count == 0) { Error = "找不到鏡頭，請確認鏡頭有接上"; return; }
            var pick = candidates[0];

            // 先用「共用唯讀」開鏡頭，視訊會議等程式同時使用時不會互相搶；不行再改用一般模式
            var mc = new MediaCapture();
            bool sharedOk = true;
            try { await InitCaptureAsync(mc, pick.Group, MediaCaptureSharingMode.SharedReadOnly); }
            catch { sharedOk = false; }
            if (!sharedOk)
            {
                mc.Dispose();
                mc = new MediaCapture();
                await InitCaptureAsync(mc, pick.Group, MediaCaptureSharingMode.ExclusiveControl);
            }

            MediaFrameSource source;
            if (!mc.FrameSources.TryGetValue(pick.Info.Id, out source))
            {
                mc.Dispose();
                Error = "無法讀取鏡頭畫面";
                return;
            }
            var rd = await mc.CreateFrameReaderAsync(source);
            var status = await rd.StartAsync();
            if (status != MediaFrameReaderStartStatus.Success)
            {
                rd.Dispose(); mc.Dispose();
                Error = "鏡頭被其他程式占用或無法啟動（" + status + "）";
                return;
            }
            shareMode = sharedOk ? "shared" : "exclusive";
            capture = mc;
            reader = rd;
            CameraName = pick.Group.DisplayName;
        }

        static async Task InitCaptureAsync(MediaCapture mc, MediaFrameSourceGroup g, MediaCaptureSharingMode mode)
        {
            await mc.InitializeAsync(new MediaCaptureInitializationSettings
            {
                SourceGroup = g,
                SharingMode = mode,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                StreamingCaptureMode = StreamingCaptureMode.Video
            });
        }

        async Task StopCameraAsync()
        {
            var rd = reader; var mc = capture;
            reader = null; capture = null;
            try { if (rd != null) { await rd.StopAsync(); rd.Dispose(); } } catch { }
            try { if (mc != null) mc.Dispose(); } catch { }
            if (form != null && !form.IsDisposed) form.ClearPreview();
        }

        // ---------------- 事件 ----------------
        async void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            if (e.Reason == SessionSwitchReason.SessionLock)
            {
                sessionLocked = true;
                while (busy) await Task.Delay(100);
                await StopCameraAsync();   // 鎖定期間關掉鏡頭
                Log("電腦已鎖定，鏡頭關閉");
                UpdateStatus();
            }
            else if (e.Reason == SessionSwitchReason.SessionUnlock)
            {
                sessionLocked = false;
                lastSeen = DateTime.Now;
                nextRetry = DateTime.MinValue;
                Log("電腦已解鎖，恢復偵測");
                UpdateStatus();
            }
        }

        public async void ExitApp()
        {
            timer.Stop();
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            while (busy) await Task.Delay(100);
            await StopCameraAsync();
            if (form != null && !form.IsDisposed) { form.AllowClose = true; form.Close(); }
            tray.Visible = false;
            tray.Dispose();
            ExitThread();
        }

        // ---------------- 介面 ----------------
        void Log(string msg)
        {
            Events.Insert(0, DateTime.Now.ToString("HH:mm:ss") + "  " + msg);
            if (Events.Count > 100) Events.RemoveAt(Events.Count - 1);
            RaiseChanged();
        }

        void RaiseChanged()
        {
            var h = Changed;
            if (h != null) h();
        }

        void RefreshMenu()
        {
            pauseItem.Text = Paused ? "繼續偵測" : "暫停偵測";
            try { startupItem.Checked = Startup.IsEnabled(); } catch { }
        }

        void UpdateStatus()
        {
            string text; Color c; State st;
            AwaySeconds = 0;
            if (Paused) { text = "已暫停"; c = Color.Gray; st = State.Paused; }
            else if (sessionLocked) { text = "電腦已鎖定"; c = Color.Gray; st = State.SessionLocked; }
            else if (Error != null) { text = "錯誤：" + Error; c = Color.OrangeRed; st = State.Error; }
            else if (reader == null) { text = "正在開啟鏡頭…"; c = Color.Gray; st = State.Starting; }
            else
            {
                AwaySeconds = (DateTime.Now - lastSeen).TotalSeconds;
                int away = (int)AwaySeconds;
                if (away < 2) { text = "有看到你" + (LastFaceCount > 1 ? "（" + LastFaceCount + " 張臉）" : ""); c = Color.LimeGreen; st = State.Present; }
                else { text = "沒看到你 " + away + " / " + Settings.TimeoutSec + " 秒"; c = Color.Gold; st = State.Away; }
            }
            if (TestMode) text = "[測試] " + text;
            State = st;
            StatusText = text;

            statusItem.Text = text;
            string tip = "AwayLock：" + text;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
            SetIcon(c);
            WriteStatusFile(text);
            RaiseChanged();

            if (selfTest)
            {
                File.AppendAllText(selfTestLog, DateTime.Now.ToString("HH:mm:ss.f") + " faces=" + LastFaceCount + " " + text + Environment.NewLine);
                if ((DateTime.Now - startedAt).TotalSeconds > 15) { selfTest = false; ExitApp(); }
            }
        }

        // 狀態紀錄（方便排查問題）：%APPDATA%\AwayLock\status.txt，每次覆寫一行
        void WriteStatusFile(string text)
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                File.WriteAllText(Path.Combine(Settings.Dir, "status.txt"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | " + text +
                    " | faces=" + LastFaceCount + " noFrameStreak=" + noFrameStreak + " restarts=" + CameraRestarts +
                    " idle=" + (int)Native.IdleSeconds() + "s camera=" + CameraName + " mode=" + shareMode +
                    " error=" + (Error ?? "none") + Environment.NewLine);
            }
            catch { }
        }

        void SetIcon(Color c)
        {
            if (c == iconColor) return;
            iconColor = c;
            var newIcon = MakeEyeIcon(c, 16);
            tray.Icon = newIcon;
            if (currentIcon != null) currentIcon.Dispose();
            currentIcon = newIcon;
        }

        public static Icon MakeEyeIcon(Color c, int size)
        {
            using (var bmp = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(bmp))
                using (var fill = new SolidBrush(c))
                using (var pen = new Pen(Color.FromArgb(60, 60, 60), size / 10f))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    float s = size / 16f;
                    g.FillEllipse(Brushes.White, 1 * s, 4 * s, 14 * s, 8 * s);
                    g.DrawEllipse(pen, 1 * s, 4 * s, 14 * s, 8 * s);
                    g.FillEllipse(fill, 5 * s, 4.5f * s, 6 * s, 7 * s);
                    g.DrawEllipse(pen, 5 * s, 4.5f * s, 6 * s, 7 * s);
                }
                IntPtr h = bmp.GetHicon();
                var icon = (Icon)Icon.FromHandle(h).Clone();
                Native.DestroyIcon(h);
                return icon;
            }
        }
    }

    // ------------------------------------------------------------------
    // 設定視窗
    // ------------------------------------------------------------------
    class SettingsForm : Form
    {
        readonly AwayLockApp app;
        public bool AllowClose;

        readonly PictureBox preview;
        readonly Label statusLabel, cameraLabel, timeoutValue, previewNote;
        readonly ProgressBar awayBar;
        readonly TrackBar timeoutBar;
        readonly CheckBox idleCheck, startupCheck;
        readonly Button pauseButton, lockButton;
        readonly ListBox eventList;
        Bitmap currentFrame;
        List<Rectangle> currentBoxes = new List<Rectangle>();
        bool updating;
        int shownEventCount = -1;

        public SettingsForm(AwayLockApp app)
        {
            this.app = app;
            Text = "AwayLock 設定" + (app.TestMode ? "（測試模式）" : "");
            Font = new Font("Microsoft JhengHei UI", 9.5f);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(860, 520);
            Icon = AwayLockApp.MakeEyeIcon(Color.LimeGreen, 32);
            BackColor = Color.White;

            // ---- 左：鏡頭預覽 ----
            preview = new PictureBox
            {
                Location = new Point(16, 16), Size = new Size(480, 270),
                BackColor = Color.FromArgb(30, 30, 30), SizeMode = PictureBoxSizeMode.Zoom
            };
            preview.Paint += PaintPreview;
            previewNote = new Label
            {
                Location = new Point(16, 290), Size = new Size(480, 20), ForeColor = Color.Gray,
                Text = "鏡頭預覽只在這個視窗開著時顯示，不會存檔或上傳。綠框 = 偵測到的人臉。"
            };

            // ---- 右：狀態與設定 ----
            int x = 516, w = 328;
            statusLabel = new Label
            {
                Location = new Point(x, 16), Size = new Size(w, 40),
                Font = new Font("Microsoft JhengHei UI", 15f, FontStyle.Bold), Text = "啟動中…"
            };
            awayBar = new ProgressBar { Location = new Point(x, 60), Size = new Size(w, 14), Maximum = 1000 };
            cameraLabel = new Label { Location = new Point(x, 80), Size = new Size(w, 40), ForeColor = Color.DimGray };

            var timeoutTitle = new Label { Location = new Point(x, 130), Size = new Size(200, 22), Text = "離開多久後鎖定" };
            timeoutValue = new Label
            {
                Location = new Point(x + 200, 130), Size = new Size(w - 200, 22),
                TextAlign = ContentAlignment.TopRight, Font = new Font(Font, FontStyle.Bold)
            };
            timeoutBar = new TrackBar
            {
                Location = new Point(x, 152), Size = new Size(w, 45),
                Minimum = 1, Maximum = 60, TickFrequency = 6, SmallChange = 1, LargeChange = 6  // ×5 秒
            };
            timeoutBar.ValueChanged += delegate
            {
                if (updating) return;
                app.SetTimeout(timeoutBar.Value * 5);
            };

            idleCheck = new CheckBox
            {
                Location = new Point(x, 200), Size = new Size(w, 24),
                Text = "有在用鍵盤或滑鼠時不鎖定（建議開啟）"
            };
            idleCheck.CheckedChanged += delegate { if (!updating) app.SetRequireIdle(idleCheck.Checked); };
            startupCheck = new CheckBox { Location = new Point(x, 228), Size = new Size(w, 24), Text = "開機時自動啟動" };
            startupCheck.CheckedChanged += delegate { if (!updating) app.SetStartup(startupCheck.Checked); };

            pauseButton = new Button { Location = new Point(x, 262), Size = new Size(158, 34) };
            pauseButton.Click += delegate { app.TogglePause(); };
            lockButton = new Button { Location = new Point(x + 170, 262), Size = new Size(158, 34), Text = "立即鎖定" };
            lockButton.Click += delegate { app.LockNow(); };

            // ---- 下：事件紀錄 ----
            var eventsTitle = new Label { Location = new Point(16, 322), Size = new Size(300, 20), Text = "最近事件" };
            eventList = new ListBox
            {
                Location = new Point(16, 344), Size = new Size(828, 130),
                IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle
            };

            var hint = new Label
            {
                Location = new Point(16, 484), Size = new Size(640, 24), ForeColor = Color.Gray,
                Text = "關閉這個視窗後 AwayLock 會繼續在背景執行；要結束請在工作列圖示上按右鍵。"
            };
            var closeButton = new Button { Location = new Point(744, 480), Size = new Size(100, 30), Text = "關閉" };
            closeButton.Click += delegate { Hide(); };

            Controls.AddRange(new Control[] {
                preview, previewNote, statusLabel, awayBar, cameraLabel, timeoutTitle, timeoutValue, timeoutBar,
                idleCheck, startupCheck, pauseButton, lockButton, eventsTitle, eventList, hint, closeButton });

            app.Changed += OnAppChanged;
            FormClosed += delegate { app.Changed -= OnAppChanged; };
            RefreshAll();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 按 X 只是隱藏視窗，程式繼續在背景執行
            if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                ClearPreview();
                return;
            }
            base.OnFormClosing(e);
        }

        void OnAppChanged()
        {
            if (IsDisposed || !Visible) return;
            RefreshAll();
        }

        void RefreshAll()
        {
            updating = true;
            try
            {
                statusLabel.Text = app.StatusText;
                switch (app.State)
                {
                    case State.Present: statusLabel.ForeColor = Color.SeaGreen; break;
                    case State.Away: statusLabel.ForeColor = Color.DarkGoldenrod; break;
                    case State.Error: statusLabel.ForeColor = Color.OrangeRed; break;
                    default: statusLabel.ForeColor = Color.Gray; break;
                }
                int pct = app.State == State.Away
                    ? (int)Math.Min(1000, app.AwaySeconds * 1000 / Math.Max(1, app.Settings.TimeoutSec)) : 0;
                awayBar.Value = Math.Max(0, Math.Min(1000, pct));

                cameraLabel.Text = "鏡頭：" + (app.CameraName.Length > 0 ? app.CameraName : "（尚未開啟）") +
                    (app.CameraRestarts > 0 ? "\n鏡頭卡住後自動重開：" + app.CameraRestarts + " 次" : "");

                int t = app.Settings.TimeoutSec;
                timeoutValue.Text = t < 60 ? t + " 秒" : (t % 60 == 0 ? (t / 60) + " 分鐘" : (t / 60) + " 分 " + (t % 60) + " 秒");
                int tv = Math.Max(timeoutBar.Minimum, Math.Min(timeoutBar.Maximum, t / 5));
                if (timeoutBar.Value != tv) timeoutBar.Value = tv;

                idleCheck.Checked = app.Settings.RequireIdle;
                bool su = false;
                try { su = Startup.IsEnabled(); } catch { }
                startupCheck.Checked = su;
                pauseButton.Text = app.Paused ? "▶ 繼續偵測" : "❚❚ 暫停偵測";

                if (shownEventCount != app.Events.Count || (app.Events.Count > 0 && (eventList.Items.Count == 0 || (string)eventList.Items[0] != app.Events[0])))
                {
                    eventList.BeginUpdate();
                    eventList.Items.Clear();
                    foreach (var ev in app.Events) eventList.Items.Add(ev);
                    eventList.EndUpdate();
                    shownEventCount = app.Events.Count;
                }
            }
            finally { updating = false; }
        }

        public void SetPreview(Bitmap frame, List<Rectangle> boxes)
        {
            var old = currentFrame;
            currentFrame = frame;
            currentBoxes = boxes;
            preview.Invalidate();
            if (old != null) old.Dispose();
        }

        public void ClearPreview()
        {
            var old = currentFrame;
            currentFrame = null;
            currentBoxes = new List<Rectangle>();
            if (!IsDisposed) preview.Invalidate();
            if (old != null) old.Dispose();
        }

        void PaintPreview(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            if (currentFrame == null)
            {
                string msg = app.Paused ? "已暫停偵測" : "等待鏡頭畫面…";
                var sz = g.MeasureString(msg, Font);
                g.DrawString(msg, Font, Brushes.Gainsboro, (preview.Width - sz.Width) / 2, (preview.Height - sz.Height) / 2);
                return;
            }
            // 等比例縮放置中
            float scale = Math.Min((float)preview.Width / currentFrame.Width, (float)preview.Height / currentFrame.Height);
            float dw = currentFrame.Width * scale, dh = currentFrame.Height * scale;
            float ox = (preview.Width - dw) / 2, oy = (preview.Height - dh) / 2;
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
            g.DrawImage(currentFrame, ox, oy, dw, dh);
            using (var pen = new Pen(Color.LimeGreen, 2.5f))
            {
                foreach (var r in currentBoxes)
                    g.DrawRectangle(pen, ox + r.X * scale, oy + r.Y * scale, r.Width * scale, r.Height * scale);
            }
        }
    }
}
