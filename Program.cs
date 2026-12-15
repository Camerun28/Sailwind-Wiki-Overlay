using System;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Timer = System.Windows.Forms.Timer;

namespace SailwindWikiOverlay
{
    internal static class Program
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HT_CAPTION = 0x2;
        private const int WM_NCHITTEST = 0x84;
        private const int HTLEFT = 10, HTRIGHT = 11, HTTOP = 12, HTTOPLEFT = 13, HTTOPRIGHT = 14, HTBOTTOM = 15, HTBOTTOMLEFT = 16, HTBOTTOMRIGHT = 17;

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            IntPtr gameHwnd = IntPtr.Zero;
            if (args.Length > 0 && long.TryParse(args[0], out long hwndVal))
            {
                gameHwnd = new IntPtr(hwndVal);
            }

            string startUrl = args.Length > 1 ? args[1] : "https://sailwind.fandom.com/wiki/Sailwind_Wiki";
            string cacheDir = args.Length > 2 ? args[2] : Path.Combine(Path.GetTempPath(), "SailwindWikiWebView2");

            Application.Run(new OverlayForm(gameHwnd, startUrl, cacheDir));
        }

        private class OverlayForm : Form
        {
            private readonly IntPtr gameHwnd;
            private readonly string startUrl;
            private readonly string cacheDir;
            private WebView2 webView;
            private Button btnAccount;
            private Timer watchdogTimer;
            private bool initialPositionSet = false;
            private bool isLoggedIn = false;
            private const int BorderGrab = 6;

            public OverlayForm(IntPtr gameHwnd, string startUrl, string cacheDir)
            {
                this.gameHwnd = gameHwnd;
                this.startUrl = startUrl;
                this.cacheDir = cacheDir;

                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                TopMost = true;
                StartPosition = FormStartPosition.Manual;
                BackColor = Color.FromArgb(24, 28, 34);
                MinimumSize = new Size(360, 280);
                Width = 620;
                Height = 760;
                Padding = new Padding(BorderGrab);

                var headerBar = new Panel
                {
                    Dock = DockStyle.Top,
                    Height = 30,
                    BackColor = Color.FromArgb(20, 24, 30)
                };

                var titleLabel = new Label
                {
                    Text = "  Sailwind Wiki  (Drag bar to move • Drag edges to resize • ']' to hide)",
                    ForeColor = Color.FromArgb(225, 205, 160),
                    Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                    Dock = DockStyle.Fill,
                    TextAlign = ContentAlignment.MiddleLeft
                };

                var btnBack = MakeHeaderButton("<", 30);
                btnBack.Click += (s, e) => { if (webView?.CanGoBack == true) webView.GoBack(); };

                var btnFwd = MakeHeaderButton(">", 30);
                btnFwd.Click += (s, e) => { if (webView?.CanGoForward == true) webView.GoForward(); };

                var btnHome = MakeHeaderButton("Home", 50);
                btnHome.Click += (s, e) => webView?.CoreWebView2?.Navigate("https://sailwind.fandom.com/wiki/Sailwind_Wiki");

                btnAccount = MakeHeaderButton("Log In", 62);
                btnAccount.ForeColor = Color.FromArgb(255, 215, 110);
                btnAccount.Click += (s, e) =>
                {
                    if (webView?.CoreWebView2 == null) return;
                    if (isLoggedIn)
                    {
                        webView.CoreWebView2.Navigate("https://sailwind.fandom.com/wiki/Special:Preferences");
                    }
                    else
                    {
                        string currentUrl = Uri.EscapeDataString(webView.CoreWebView2.Source ?? startUrl);
                        webView.CoreWebView2.Navigate($"https://auth.fandom.com/signin?redirect={currentUrl}");
                    }
                };

                MouseEventHandler dragHandler = (s, e) =>
                {
                    if (e.Button == MouseButtons.Left)
                    {
                        ReleaseCapture();
                        SendMessage(Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
                    }
                };
                headerBar.MouseDown += dragHandler;
                titleLabel.MouseDown += dragHandler;

                headerBar.Controls.Add(titleLabel);
                headerBar.Controls.Add(btnAccount);
                headerBar.Controls.Add(btnHome);
                headerBar.Controls.Add(btnFwd);
                headerBar.Controls.Add(btnBack);

                webView = new WebView2 { Dock = DockStyle.Fill };

                Controls.Add(webView);
                Controls.Add(headerBar);

                SetInitialBounds();
                Load += async (s, e) => await InitBrowserAsync();
            }

            private static Button MakeHeaderButton(string text, int width)
            {
                var btn = new Button
                {
                    Text = text,
                    Width = width,
                    Dock = DockStyle.Right,
                    FlatStyle = FlatStyle.Flat,
                    ForeColor = Color.WhiteSmoke,
                    BackColor = Color.FromArgb(36, 42, 52),
                    Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                    Cursor = Cursors.Hand
                };
                btn.FlatAppearance.BorderSize = 0;
                return btn;
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_NCHITTEST)
                {
                    base.WndProc(ref m);
                    Point pos = PointToClient(new Point(m.LParam.ToInt32()));
                    bool left = pos.X <= BorderGrab;
                    bool right = pos.X >= ClientSize.Width - BorderGrab;
                    bool top = pos.Y <= BorderGrab;
                    bool bottom = pos.Y >= ClientSize.Height - BorderGrab;

                    if (top && left) m.Result = (IntPtr)HTTOPLEFT;
                    else if (top && right) m.Result = (IntPtr)HTTOPRIGHT;
                    else if (bottom && left) m.Result = (IntPtr)HTBOTTOMLEFT;
                    else if (bottom && right) m.Result = (IntPtr)HTBOTTOMRIGHT;
                    else if (left) m.Result = (IntPtr)HTLEFT;
                    else if (right) m.Result = (IntPtr)HTRIGHT;
                    else if (top) m.Result = (IntPtr)HTTOP;
                    else if (bottom) m.Result = (IntPtr)HTBOTTOM;
                    return;
                }
                base.WndProc(ref m);
            }

            private void SetInitialBounds()
            {
                if (initialPositionSet) return;
                initialPositionSet = true;

                if (gameHwnd == IntPtr.Zero || !GetClientRect(gameHwnd, out RECT r)) return;
                int winW = r.Right - r.Left;
                int winH = r.Bottom - r.Top;
                if (winW <= 0 || winH <= 0) return;

                POINT tl = new POINT { X = 28, Y = (int)(winH * 0.08f) };
                ClientToScreen(gameHwnd, ref tl);

                int w = Math.Max(520, (int)(winW * 0.44f));
                int h = Math.Max(420, (int)(winH * 0.84f));
                SetBounds(tl.X, tl.Y, w, h);
            }

            private async Task InitBrowserAsync()
            {
                Directory.CreateDirectory(cacheDir);
                var env = await CoreWebView2Environment.CreateAsync(null, cacheDir);
                await webView.EnsureCoreWebView2Async(env);

                // Layout-only responsive CSS so narrow panel doesn't clip left margin (no ad-blocking)
                await webView.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(@"
                    window.addEventListener('DOMContentLoaded', () => {
                        if (!location.hostname.endsWith('fandom.com') || location.hostname === 'auth.fandom.com') return;
                        const style = document.createElement('style');
                        style.textContent = `
                            .global-explore-navigation { display: none !important; }
                            .main-container, .resizable-container {
                                margin-left: 0 !important;
                                padding-left: 12px !important;
                                width: 100% !important;
                                max-width: 100% !important;
                            }
                            .page__main { width: 100% !important; }
                        `;
                        document.head.appendChild(style);
                    });
                ");

                // Detect login state after each page load and update header button
                webView.CoreWebView2.NavigationCompleted += async (s, e) =>
                {
                    if (!e.IsSuccess) return;
                    try
                    {
                        string rawUser = await webView.CoreWebView2.ExecuteScriptAsync(
                            "window.mw && mw.config ? mw.config.get('wgUserName') : null"
                        );
                        bool signedIn = !string.IsNullOrEmpty(rawUser) && rawUser != "null";
                        isLoggedIn = signedIn;
                        btnAccount.Text = signedIn ? "Prefs" : "Log In";
                        btnAccount.ForeColor = signedIn ? Color.FromArgb(145, 225, 165) : Color.FromArgb(255, 215, 110);
                    }
                    catch { }
                };

                webView.CoreWebView2.Navigate(startUrl);

                watchdogTimer = new Timer { Interval = 250 };
                watchdogTimer.Tick += (s, e) =>
                {
                    if (gameHwnd != IntPtr.Zero && !IsWindow(gameHwnd))
                    {
                        Application.Exit();
                    }
                };
                watchdogTimer.Start();

                _ = Task.Run(ListenForCommandsAsync);
            }

            private async Task ListenForCommandsAsync()
            {
                while (!IsDisposed)
                {
                    try
                    {
                        using (var server = new NamedPipeServerStream("SailwindWikiPipe", PipeDirection.In))
                        {
                            await server.WaitForConnectionAsync();
                            using (var reader = new StreamReader(server, Encoding.UTF8))
                            {
                                string cmd = await reader.ReadLineAsync();
                                if (string.IsNullOrEmpty(cmd)) continue;

                                BeginInvoke((Action)(() =>
                                {
                                    if (cmd == "TOGGLE")
                                    {
                                        Visible = !Visible;
                                    }
                                    else if (cmd.StartsWith("NAV:"))
                                    {
                                        Visible = true;
                                        webView?.CoreWebView2?.Navigate(cmd.Substring(4));
                                    }
                                    else if (cmd == "QUIT")
                                    {
                                        Application.Exit();
                                    }
                                }));
                            }
                        }
                    }
                    catch { await Task.Delay(100); }
                }
            }
        }
    }
}