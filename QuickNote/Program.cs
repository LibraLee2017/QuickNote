using System;
using System.Threading;
using System.Windows.Forms;

namespace QuickNote
{
    internal static class Program
    {
        private const string MutexName = "QuickNote_SingleInstance_Mutex";
        private static Mutex _mutex;

        [STAThread]
        private static void Main()
        {
            bool createdNew;
            _mutex = new Mutex(true, MutexName, out createdNew);
            if (!createdNew)
            {
                // 已有实例在跑：广播唤醒消息，让已有实例弹出输入框。
                uint msg = NativeMethods.RegisterWindowMessage("QuickNote.ShowMe");
                if (msg != 0)
                {
                    NativeMethods.PostMessage(new IntPtr(NativeMethods.HWND_BROADCAST),
                        msg, IntPtr.Zero, IntPtr.Zero);
                }
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                Application.Run(new MainForm());
            }
            finally
            {
                try { _mutex.ReleaseMutex(); }
                catch (ApplicationException) { }
                _mutex.Dispose();
            }
        }
    }
}
