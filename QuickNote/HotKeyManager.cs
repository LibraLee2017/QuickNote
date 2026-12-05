using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace QuickNote
{
    /// <summary>全局热键注册/注销。注册失败时由调用方切换到备用组合。</summary>
    internal sealed class HotKeyManager : IDisposable
    {
        public const int WM_HOTKEY = 0x0312;

        private readonly IntPtr _handle;
        private readonly int _id;
        private uint _modifiers;
        private Keys _key;
        private bool _registered;
        private bool _disposed;

        public HotKeyManager(IntPtr handle, int id)
        {
            _handle = handle;
            _id = id;
        }

        public HotKeySetting Current { get; private set; }

        public string LastError { get; private set; }

        public bool TryRegister(HotKeySetting setting)
        {
            Unregister();
            if (setting == null) return false;

            _modifiers = setting.Modifiers();
            _key = setting.ToKeys();
            bool ok = NativeMethods.RegisterHotKey(_handle, _id, _modifiers, (uint)_key);
            if (!ok)
            {
                int error = Marshal.GetLastWin32Error();
                LastError = "热键 " + setting.Display() + " 注册失败（Win32 错误 " + error + "）";
                return false;
            }
            _registered = true;
            Current = setting;
            LastError = null;
            return true;
        }

        public void Unregister()
        {
            if (_registered)
            {
                NativeMethods.UnregisterHotKey(_handle, _id);
                _registered = false;
            }
        }

        public bool IsMatchingMessage(Message m)
        {
            return m.Msg == WM_HOTKEY && m.WParam.ToInt32() == _id;
        }

        public void Dispose()
        {
            if (_disposed) return;
            Unregister();
            _disposed = true;
        }
    }
}
