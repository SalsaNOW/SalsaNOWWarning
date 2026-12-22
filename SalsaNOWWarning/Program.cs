using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace GfnOpenUrl
{
    internal static class Program
    {
        // Update these when GeForce NOW ships a new runtime SDK version.
        private const string GfnSdkVersion = "5.0.0.39012467";
        private const float GfnSdkVersionMajor = 5.0f;

        // Consumer alert settings. TargetCountryCode is an ISO 3166-1 Alpha-2 code.
        private const string TargetCountryCode = "JO"; // Jordan
        private const string TargetUrl = "https://dpadguy.github.io/SalsaNOW-AlertPage/";
        private const string LogFolderName = "SalsaNOWWarning";
        private const string LogFileName = "SalsaNOWWarning.log";

        private const int gfnSuccess = 0;
        private const int gfnDllNotPresent = -2;
        private const int gfnAPINotFound = -17;
        private const int gfnThrottled = -24;

        private const int SW_HIDE = 0;
        private const int STD_OUTPUT_HANDLE = -11;
        private const int STD_ERROR_HANDLE = -12;

        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;

        private static IntPtr _nulHandle = IntPtr.Zero;

        [StructLayout(LayoutKind.Sequential)]
        private struct GfnClientInfoBuffer
        {
            public uint apiVersion;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
            public byte[] raw;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int InitializeV3Fn([MarshalAs(UnmanagedType.LPStr)] string version);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int InitializeV2Fn(float version);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void ShutdownFn();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GetClientInfoFn(ref GfnClientInfoBuffer clientInfo);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int OpenUrlFn([MarshalAs(UnmanagedType.LPStr)] string url);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryW(string path);

        [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(
            string lpFileName,
            uint dwDesiredAccess,
            uint dwShareMode,
            IntPtr lpSecurityAttributes,
            uint dwCreationDisposition,
            uint dwFlagsAndAttributes,
            IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetStdHandle(int nStdHandle, IntPtr hHandle);

        private static int Main(string[] args)
        {
            HideConsoleAndSilenceStdHandles();
            return Run(args);
        }

        private static void HideConsoleAndSilenceStdHandles()
        {
            IntPtr hWnd = GetConsoleWindow();
            if (hWnd != IntPtr.Zero)
            {
                ShowWindow(hWnd, SW_HIDE);
            }

            try
            {
                IntPtr invalidHandle = new IntPtr(-1);
                _nulHandle = CreateFileW(
                    "NUL",
                    GENERIC_WRITE,
                    FILE_SHARE_READ | FILE_SHARE_WRITE,
                    IntPtr.Zero,
                    OPEN_EXISTING,
                    0,
                    IntPtr.Zero);

                if (_nulHandle != IntPtr.Zero && _nulHandle != invalidHandle)
                {
                    SetStdHandle(STD_OUTPUT_HANDLE, _nulHandle);
                    SetStdHandle(STD_ERROR_HANDLE, _nulHandle);
                }
            }
            catch
            {
                // Ignore handle redirection errors
            }
        }

        private static string GetLogPath()
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(root))
            {
                root = Path.GetTempPath();
            }

            return Path.Combine(Path.Combine(root, LogFolderName), LogFileName);
        }

        private static void Log(string message)
        {
            try
            {
                string path = GetLogPath();
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.AppendAllText(
                    path,
                    "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + message + Environment.NewLine);
            }
            catch
            {
                // The alert itself must not fail because the log file is unavailable.
            }
        }

        private static string ResolveGfnDllPath()
        {
            string programW6432 = Environment.GetEnvironmentVariable("ProgramW6432");
            string[] candidateRoots =
            {
                programW6432,
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
            };

            foreach (string root in candidateRoots)
            {
                if (string.IsNullOrEmpty(root) || root.Trim().Length == 0)
                {
                    continue;
                }

                string candidate = Path.Combine(root, @"NVIDIA Corporation\GeForceNOW\SDK\GFN_V2.dll");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            string fallbackRoot = (!string.IsNullOrEmpty(programW6432) && programW6432.Trim().Length > 0)
                ? programW6432
                : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

            return Path.Combine(fallbackRoot, @"NVIDIA Corporation\GeForceNOW\SDK\GFN_V2.dll");
        }

        private static bool OpenUrlLocally(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
                Log("Opened the alert locally: " + url);
                return true;
            }
            catch (Exception ex)
            {
                Log("Could not open the alert locally (" + url + "): " + ex.Message);
                return false;
            }
        }

        private static void OpenUrlViaGfn(OpenUrlFn openUrl, string url)
        {
            int rc = openUrl(url);
            if (rc == gfnThrottled)
            {
                Thread.Sleep(2500);
                rc = openUrl(url);
            }

            if (rc < 0)
            {
                Log("gfnOpenURLOnClient returned " + rc + " for " + url + "; opening it locally too.");
            }
        }

        private static int Run(string[] args)
        {
            string dllPath = ResolveGfnDllPath();
            IntPtr lib = LoadLibraryW(dllPath);
            if (lib == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                Log("Could not load GFN SDK from " + dllPath + " (Win32 error " + error + "). Opening the alert locally as a fallback.");
                OpenUrlLocally(TargetUrl);
                return gfnSuccess;
            }

            int result = Initialize(lib);
            if (result < 0)
            {
                Log("GFN SDK initialization failed with " + result + " (SDK version " + GfnSdkVersion + "). Opening the alert locally as a fallback.");
                OpenUrlLocally(TargetUrl);
                return gfnSuccess;
            }

            try
            {
                int countryResult = CheckClientCountry(lib);
                if (countryResult < 0)
                {
                    Log("Could not read the GFN client country code (result " + countryResult + "). Opening the alert locally as a fallback.");
                    OpenUrlLocally(TargetUrl);
                    return gfnSuccess;
                }

                if (countryResult == 0)
                {
                    Log("GFN client country is not " + TargetCountryCode + "; alert skipped.");
                    return gfnSuccess;
                }

                Log("GFN client country is " + TargetCountryCode + "; opening the alert.");
                OpenUrlFn openUrl = GetFn<OpenUrlFn>(lib, "gfnOpenURLOnClient");
                if (openUrl != null)
                {
                    OpenUrlViaGfn(openUrl, TargetUrl);
                }
                else
                {
                    Log("gfnOpenURLOnClient was not found in the GFN SDK; opening the alert locally only.");
                }

                OpenUrlLocally(TargetUrl);
                return gfnSuccess;
            }
            finally
            {
                Shutdown(lib);
            }
        }

        // Returns 1 for the target country, 0 for another country, and a negative GFN result code on error.
        private static int CheckClientCountry(IntPtr lib)
        {
            GetClientInfoFn getClientInfo = GetFn<GetClientInfoFn>(lib, "gfnGetClientInfo")
                ?? GetFn<GetClientInfoFn>(lib, "GfnGetClientInfo");

            if (getClientInfo == null)
            {
                return gfnAPINotFound;
            }

            GfnClientInfoBuffer buf = new GfnClientInfoBuffer
            {
                apiVersion = 1,
                raw = new byte[256]
            };

            int rc = getClientInfo(ref buf);
            if (rc < 0)
            {
                return rc;
            }

            for (int i = 0; i < buf.raw.Length - 2; i++)
            {
                byte b0 = buf.raw[i];
                byte b1 = buf.raw[i + 1];
                byte b2 = buf.raw[i + 2];

                if (b0 >= (byte)'A' && b0 <= (byte)'Z' &&
                    b1 >= (byte)'A' && b1 <= (byte)'Z' &&
                    b2 == 0)
                {
                    string code = Encoding.ASCII.GetString(buf.raw, i, 2);
                    if (string.Equals(code, TargetCountryCode, StringComparison.OrdinalIgnoreCase))
                    {
                        return 1;
                    }
                }
            }

            return 0;
        }

        private static int Initialize(IntPtr lib)
        {
            int v3Result = gfnAPINotFound;
            InitializeV3Fn initV3 = GetFn<InitializeV3Fn>(lib, "gfnInitializeRuntimeSdk3");
            if (initV3 != null)
            {
                v3Result = initV3(GfnSdkVersion);
                if (v3Result >= 0)
                {
                    Log("Initialized the GFN SDK with version " + GfnSdkVersion + ".");
                    return v3Result;
                }

                Log("gfnInitializeRuntimeSdk3(" + GfnSdkVersion + ") failed with " + v3Result + ".");
            }

            InitializeV2Fn initV2 = GetFn<InitializeV2Fn>(lib, "gfnInitializeRuntimeSdk2");
            if (initV2 != null)
            {
                int v2Result = initV2(GfnSdkVersionMajor);
                if (v2Result >= 0)
                {
                    Log("Initialized the GFN SDK with major version " + GfnSdkVersionMajor + ".");
                }
                else
                {
                    Log("gfnInitializeRuntimeSdk2(" + GfnSdkVersionMajor + ") failed with " + v2Result + ".");
                }

                return v2Result;
            }

            if (initV3 != null)
            {
                return v3Result;
            }

            Log("Neither gfnInitializeRuntimeSdk3 nor gfnInitializeRuntimeSdk2 was found in the GFN SDK.");
            return gfnAPINotFound;
        }

        private static void Shutdown(IntPtr lib)
        {
            ShutdownFn shutdown = GetFn<ShutdownFn>(lib, "gfnShutdownRuntimeSdk2");
            if (shutdown != null)
            {
                shutdown();
            }
        }

        private static T GetFn<T>(IntPtr lib, string name) where T : Delegate
        {
            IntPtr proc = GetProcAddress(lib, name);
            if (proc == IntPtr.Zero)
            {
                return null;
            }

            return (T)Marshal.GetDelegateForFunctionPointer(proc, typeof(T));
        }
    }
}