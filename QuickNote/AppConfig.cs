using System;
using System.IO;
using System.Runtime.Serialization;
using System.Windows.Forms;

namespace QuickNote
{
    [DataContract]
    public class HotKeySetting
    {
        [DataMember(Name = "ctrl", Order = 0)] public bool Ctrl { get; set; }
        [DataMember(Name = "alt", Order = 1)] public bool Alt { get; set; }
        [DataMember(Name = "shift", Order = 2)] public bool Shift { get; set; }
        [DataMember(Name = "win", Order = 3)] public bool Win { get; set; }
        [DataMember(Name = "key", Order = 4)] public string Key { get; set; }

        public static HotKeySetting Default()
        {
            HotKeySetting s = new HotKeySetting();
            s.Ctrl = true;
            s.Key = "OemSemicolon"; // Ctrl + ;
            return s;
        }

        public static HotKeySetting Fallback()
        {
            HotKeySetting s = new HotKeySetting();
            s.Ctrl = true;
            s.Shift = true;
            s.Key = "Space"; // Ctrl + Shift + Space
            return s;
        }

        public static HotKeySetting CaptureDefault()
        {
            HotKeySetting s = new HotKeySetting();
            s.Ctrl = true;
            s.Shift = true;
            s.Key = "S"; // Ctrl + Shift + S
            return s;
        }

        public static HotKeySetting CaptureFallback()
        {
            HotKeySetting s = new HotKeySetting();
            s.Ctrl = true;
            s.Alt = true;
            s.Key = "S"; // Ctrl + Alt + S（截图备用键）
            return s;
        }

        public static HotKeySetting ListDefault()
        {
            HotKeySetting s = new HotKeySetting();
            s.Ctrl = true;
            s.Shift = true;
            s.Key = "L"; // Ctrl + Shift + L（打开列表）
            return s;
        }

        public static HotKeySetting ListFallback()
        {
            HotKeySetting s = new HotKeySetting();
            s.Ctrl = true;
            s.Alt = true;
            s.Key = "L"; // Ctrl + Alt + L（列表备用键）
            return s;
        }

        public static HotKeySetting SnipDefault()
        {
            HotKeySetting s = new HotKeySetting();
            s.Key = "F1"; // 快速截图（对齐 Snipaste）
            return s;
        }

        public static HotKeySetting SnipFallback()
        {
            HotKeySetting s = new HotKeySetting();
            s.Ctrl = true;
            s.Shift = true;
            s.Key = "F1"; // Ctrl + Shift + F1
            return s;
        }

        public static HotKeySetting PinDefault()
        {
            HotKeySetting s = new HotKeySetting();
            s.Key = "F3"; // 贴图（对齐 Snipaste）
            return s;
        }

        public static HotKeySetting PinFallback()
        {
            HotKeySetting s = new HotKeySetting();
            s.Ctrl = true;
            s.Shift = true;
            s.Key = "F3"; // Ctrl + Shift + F3
            return s;
        }

        /// <summary>快速记录的第二快捷键：F5（与 Ctrl + ; 同时生效）。</summary>
        public static HotKeySetting SecondDefault()
        {
            HotKeySetting s = new HotKeySetting();
            s.Key = "F5";
            return s;
        }

        /// <summary>打开 / 收起列表的第二快捷键：F7（与 Ctrl + Shift + L 同时生效）。</summary>
        public static HotKeySetting ListSecondDefault()
        {
            HotKeySetting s = new HotKeySetting();
            s.Key = "F7";
            return s;
        }

        /// <summary>两个组合是否完全相同（用于避免把同一个键注册两次）。</summary>
        public bool SameAs(HotKeySetting other)
        {
            if (other == null) return false;
            return Ctrl == other.Ctrl && Alt == other.Alt && Shift == other.Shift &&
                   Win == other.Win &&
                   string.Equals(Key, other.Key, StringComparison.OrdinalIgnoreCase);
        }

        public uint Modifiers()
        {
            uint m = 0;
            if (Alt) m |= NativeMethods.MOD_ALT;
            if (Ctrl) m |= NativeMethods.MOD_CONTROL;
            if (Shift) m |= NativeMethods.MOD_SHIFT;
            if (Win) m |= NativeMethods.MOD_WIN;
            return m | NativeMethods.MOD_NOREPEAT;
        }

        public Keys ToKeys()
        {
            Keys k;
            if (string.IsNullOrEmpty(Key) || !Enum.TryParse<Keys>(Key, true, out k))
            {
                return Keys.OemSemicolon;
            }
            return k;
        }

        public string Display()
        {
            string s = string.Empty;
            if (Ctrl) s += "Ctrl + ";
            if (Alt) s += "Alt + ";
            if (Shift) s += "Shift + ";
            if (Win) s += "Win + ";
            return s + Humanize(Key);
        }

        private static string Humanize(string key)
        {
            if (string.IsNullOrEmpty(key)) return "?";
            if (key == "OemSemicolon") return ";";
            if (key == "Space") return "Space";
            return key;
        }
    }

    [DataContract]
    public class AppConfig
    {
        [DataMember(Name = "hotkey", Order = 0)] public HotKeySetting HotKey { get; set; }
        [DataMember(Name = "hotkeyFallback", Order = 1)] public HotKeySetting HotKeyFallback { get; set; }
        [DataMember(Name = "undoSeconds", Order = 2)] public int UndoSeconds { get; set; }
        [DataMember(Name = "capsuleMargin", Order = 3)] public int CapsuleMargin { get; set; }
        [DataMember(Name = "showSourceWindow", Order = 4)] public bool ShowSourceWindow { get; set; }
        [DataMember(Name = "autoStart", Order = 5)] public bool AutoStart { get; set; }
        [DataMember(Name = "hotkeyCapture", Order = 6)] public HotKeySetting HotKeyCapture { get; set; }
        [DataMember(Name = "hotkeyCaptureFallback", Order = 7)] public HotKeySetting HotKeyCaptureFallback { get; set; }
        [DataMember(Name = "hotkeyList", Order = 8)] public HotKeySetting HotKeyList { get; set; }
        [DataMember(Name = "hotkeyListFallback", Order = 9)] public HotKeySetting HotKeyListFallback { get; set; }
        [DataMember(Name = "hotkeySnip", Order = 10)] public HotKeySetting HotKeySnip { get; set; }
        [DataMember(Name = "hotkeySnipFallback", Order = 11)] public HotKeySetting HotKeySnipFallback { get; set; }
        [DataMember(Name = "hotkeyPin", Order = 12)] public HotKeySetting HotKeyPin { get; set; }
        [DataMember(Name = "hotkeyPinFallback", Order = 13)] public HotKeySetting HotKeyPinFallback { get; set; }
        // 第二快捷键（与主键同时生效，不是"主键失败才启用"的备用键）。
        [DataMember(Name = "hotkeySecond", Order = 14)] public HotKeySetting HotKeySecond { get; set; }
        [DataMember(Name = "hotkeyListSecond", Order = 15)] public HotKeySetting HotKeyListSecond { get; set; }
        // 胶囊位置记忆：拖动后保存，重启恢复；CapsuleSaved=false 时回退默认右下角。
        [DataMember(Name = "capsuleSaved", Order = 16)] public bool CapsuleSaved { get; set; }
        [DataMember(Name = "capsuleLeft", Order = 17)] public int CapsuleLeft { get; set; }
        [DataMember(Name = "capsuleTop", Order = 18)] public int CapsuleTop { get; set; }

        [IgnoreDataMember]
        public string FilePath { get; set; }

        public static AppConfig Default(string dir)
        {
            AppConfig c = new AppConfig();
            c.HotKey = HotKeySetting.Default();
            c.HotKeyFallback = HotKeySetting.Fallback();
            c.UndoSeconds = 5;
            c.CapsuleMargin = 18;
            c.ShowSourceWindow = true;
            c.AutoStart = false;
            c.HotKeyCapture = HotKeySetting.CaptureDefault();
            c.HotKeyCaptureFallback = HotKeySetting.CaptureFallback();
            c.HotKeyList = HotKeySetting.ListDefault();
            c.HotKeyListFallback = HotKeySetting.ListFallback();
            c.HotKeySnip = HotKeySetting.SnipDefault();
            c.HotKeySnipFallback = HotKeySetting.SnipFallback();
            c.HotKeyPin = HotKeySetting.PinDefault();
            c.HotKeyPinFallback = HotKeySetting.PinFallback();
            c.HotKeySecond = HotKeySetting.SecondDefault();
            c.HotKeyListSecond = HotKeySetting.ListSecondDefault();
            c.FilePath = Path.Combine(dir, "config.json");
            return c;
        }

        public static AppConfig Load(string dir)
        {
            AppConfig defaults = AppConfig.Default(dir);
            try
            {
                if (!File.Exists(defaults.FilePath))
                {
                    JsonHelper.AtomicWrite(defaults.FilePath, JsonHelper.Serialize<AppConfig>(defaults));
                    return defaults;
                }
                string json = File.ReadAllText(defaults.FilePath);
                AppConfig loaded = JsonHelper.Deserialize<AppConfig>(json);
                if (loaded == null) return defaults;
                // DataContractJsonSerializer 不调用构造函数，字段可能为 null，逐一补齐。
                if (loaded.HotKey == null) loaded.HotKey = HotKeySetting.Default();
                if (loaded.HotKeyFallback == null) loaded.HotKeyFallback = HotKeySetting.Fallback();
                if (loaded.HotKeyCapture == null) loaded.HotKeyCapture = HotKeySetting.CaptureDefault();
                if (loaded.HotKeyCaptureFallback == null) loaded.HotKeyCaptureFallback = HotKeySetting.CaptureFallback();
                if (loaded.HotKeyList == null) loaded.HotKeyList = HotKeySetting.ListDefault();
                if (loaded.HotKeyListFallback == null) loaded.HotKeyListFallback = HotKeySetting.ListFallback();
                if (loaded.HotKeySnip == null) loaded.HotKeySnip = HotKeySetting.SnipDefault();
                if (loaded.HotKeySnipFallback == null) loaded.HotKeySnipFallback = HotKeySetting.SnipFallback();
                if (loaded.HotKeyPin == null) loaded.HotKeyPin = HotKeySetting.PinDefault();
                if (loaded.HotKeyPinFallback == null) loaded.HotKeyPinFallback = HotKeySetting.PinFallback();
                // 旧配置没有第二快捷键字段：补默认值，老用户升级后自动获得 F5 / F7。
                if (loaded.HotKeySecond == null) loaded.HotKeySecond = HotKeySetting.SecondDefault();
                if (loaded.HotKeyListSecond == null) loaded.HotKeyListSecond = HotKeySetting.ListSecondDefault();
                if (loaded.UndoSeconds < 1 || loaded.UndoSeconds > 60) loaded.UndoSeconds = 5;
                if (loaded.CapsuleMargin < 0 || loaded.CapsuleMargin > 200) loaded.CapsuleMargin = 18;
                loaded.FilePath = defaults.FilePath;
                return loaded;
            }
            catch (Exception)
            {
                return defaults;
            }
        }

        /// <summary>把当前配置写回磁盘（托盘菜单改开机自启时调用）。</summary>
        public void Save()
        {
            try
            {
                if (!string.IsNullOrEmpty(FilePath))
                {
                    JsonHelper.AtomicWrite(FilePath, JsonHelper.Serialize<AppConfig>(this));
                }
            }
            catch (Exception)
            {
                // 写配置失败不影响运行中的便签数据。
            }
        }
    }
}
