using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace SailwindWikiMod
{
    [BepInPlugin("com.yourname.sailwindwiki", "Sailwind In-Game Wiki", "0.7.1")]
    public class WikiPlugin : BaseUnityPlugin
    {
        public static WikiPlugin Instance { get; private set; }

        private ConfigEntry<KeyCode> toggleUnityKey;
        private ConfigEntry<int> toggleVirtualKeyCode;
        private ConfigEntry<string> defaultPage;
        private const string BaseWikiUrl = "https://sailwind.fandom.com/wiki/";

        private Process overlayProcess;
        private bool isVisible = false;
        private bool wasVKeyDown = false;
        private IntPtr gameHwnd = IntPtr.Zero;

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        [DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);

        private void Awake()
        {
            Instance = this;
            toggleUnityKey = Config.Bind("Controls", "OpenWikiKey", KeyCode.RightBracket, "Unity KeyCode to toggle the wiki overlay.");
            toggleVirtualKeyCode = Config.Bind("Controls", "OpenWikiVirtualKeyCode", 0xDD, "Windows Virtual-Key code fallback (0xDD = ']').");
            defaultPage = Config.Bind("General", "DefaultWikiPage", "Sailwind_Wiki", "Default wiki page slug.");
            Logger.LogInfo($"Sailwind In-Game Wiki 0.7.1 loaded! Press '{toggleUnityKey.Value}' to toggle.");
        }

        private void Update()
        {
            bool unityPressed = Input.GetKeyDown(toggleUnityKey.Value);
            bool vKeyDown = (GetAsyncKeyState(toggleVirtualKeyCode.Value) & 0x8000) != 0;
            bool winPressed = vKeyDown && !wasVKeyDown;
            wasVKeyDown = vKeyDown;

            if (unityPressed || winPressed)
            {
                Logger.LogInfo($"Toggle key detected! unity={unityPressed}, win32={winPressed}");
                ToggleWiki();
            }

            if (isVisible)
            {
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
            }
        }

        public void ToggleWiki()
        {
            if (overlayProcess == null || overlayProcess.HasExited)
            {
                if (overlayProcess != null && overlayProcess.HasExited)
                {
                    Logger.LogWarning($"Previous overlay helper exited with code: {overlayProcess.ExitCode}");
                }
                LaunchHelper(defaultPage.Value);
                isVisible = true;
                return;
            }

            isVisible = !isVisible;
            Logger.LogInfo($"Sending TOGGLE to helper (isVisible={isVisible})");
            SendPipeCommand("TOGGLE");

            if (!isVisible)
            {
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                if (gameHwnd != IntPtr.Zero) SetFocus(gameHwnd);
            }
        }

        public void OpenWikiPage(string pageSlug)
        {
            string cleanSlug = string.IsNullOrWhiteSpace(pageSlug) ? "Sailwind_Wiki" : pageSlug.Trim().Replace(" ", "_");
            string fullUrl = BaseWikiUrl + cleanSlug;

            if (overlayProcess == null || overlayProcess.HasExited)
            {
                LaunchHelper(cleanSlug);
                isVisible = true;
                return;
            }

            isVisible = true;
            SendPipeCommand("NAV:" + fullUrl);
        }

        private void LaunchHelper(string initialSlug)
        {
            string pluginDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string helperExe = Path.Combine(pluginDir, "SailwindWikiOverlay.exe");

            if (!File.Exists(helperExe))
            {
                Logger.LogError("Missing helper executable at: " + helperExe);
                return;
            }

            gameHwnd = Process.GetCurrentProcess().MainWindowHandle;
            if (gameHwnd == IntPtr.Zero) gameHwnd = GetActiveWindow();

            string startUrl = BaseWikiUrl + initialSlug.Trim().Replace(" ", "_");
            string cacheDir = Path.Combine(Paths.CachePath, "SailwindWikiWebView2");

            Logger.LogInfo($"Launching helper: {helperExe} (hwnd={gameHwnd.ToInt64()})");
            overlayProcess = Process.Start(new ProcessStartInfo
            {
                FileName = helperExe,
                Arguments = $"{gameHwnd.ToInt64()} \"{startUrl}\" \"{cacheDir}\"",
                WorkingDirectory = pluginDir,
                UseShellExecute = false
            });
        }

        private static void SendPipeCommand(string command)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", "SailwindWikiPipe", PipeDirection.Out))
                {
                    client.Connect(250);
                    using (var writer = new StreamWriter(client, Encoding.UTF8))
                    {
                        writer.WriteLine(command);
                        writer.Flush();
                    }
                }
            }
            catch (Exception ex)
            {
                Instance?.Logger.LogWarning("Pipe send failed: " + ex.Message);
            }
        }

        private void OnDestroy()
        {
            SendPipeCommand("QUIT");
        }
    }
}