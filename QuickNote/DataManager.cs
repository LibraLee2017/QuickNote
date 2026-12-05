using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace QuickNote
{
    /// <summary>
    /// 本地数据仓：%LOCALAPPDATA%\QuickNote\ 下的 notes.json / notes.json.bak / archive.json。
    /// 纯本地存储，不联网、不上传。写入异步串行执行，写前自动备份。
    /// </summary>
    internal sealed class DataManager
    {
        public event EventHandler Changed;

        private readonly object _sync = new object();
        private readonly object _writeLock = new object();
        private readonly string _dir;
        private readonly string _notesPath;
        private readonly string _bakPath;
        private readonly string _archivePath;

        private List<NoteItem> _notes = new List<NoteItem>();
        private List<NoteItem> _archive = new List<NoteItem>();

        public string DataFolder { get { return _dir; } }
        public string NotesPath { get { return _notesPath; } }
        public string LastError { get; private set; }
        public int UndoSeconds { get; set; }

        public DataManager(int undoSeconds)
            : this(undoSeconds, null)
        {
        }

        /// <summary>可注入数据目录，供冒烟测试隔离使用（默认仍为 %LOCALAPPDATA%\QuickNote）。</summary>
        public DataManager(int undoSeconds, string folder)
        {
            UndoSeconds = undoSeconds > 0 ? undoSeconds : 5;
            _dir = string.IsNullOrEmpty(folder)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "QuickNote")
                : folder;
            _notesPath = Path.Combine(_dir, "notes.json");
            _bakPath = Path.Combine(_dir, "notes.json.bak");
            _archivePath = Path.Combine(_dir, "archive.json");
            try
            {
                if (!Directory.Exists(_dir)) Directory.CreateDirectory(_dir);
            }
            catch (Exception ex)
            {
                LastError = "无法创建数据目录：" + ex.Message;
            }
            Load();
        }

        private void Load()
        {
            lock (_sync)
            {
                List<NoteItem> loaded = ReadWithBackup(_notesPath, _bakPath);
                _notes = loaded ?? new List<NoteItem>();
                _notes.RemoveAll(delegate(NoteItem n) { return n == null || string.IsNullOrEmpty(n.Id); });
                SortForDisplay(_notes);

                List<NoteItem> history = ReadQuiet(_archivePath);
                _archive = history ?? new List<NoteItem>();
                _archive.RemoveAll(delegate(NoteItem n) { return n == null || string.IsNullOrEmpty(n.Id); });
            }
        }

        private List<NoteItem> ReadWithBackup(string path, string backup)
        {
            List<NoteItem> result = ReadQuiet(path);
            if (result != null) return result;
            if (!string.IsNullOrEmpty(backup) && File.Exists(backup))
            {
                result = ReadQuiet(backup);
                if (result != null)
                {
                    LastError = "主数据文件不可用，已从 notes.json.bak 恢复";
                    return result;
                }
            }
            return null;
        }

        private List<NoteItem> ReadQuiet(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string json = File.ReadAllText(path);
                return JsonHelper.Deserialize<List<NoteItem>>(json);
            }
            catch (Exception ex)
            {
                LastError = "读取 " + Path.GetFileName(path) + " 失败：" + ex.Message;
                Quarantine(path);
                return null;
            }
        }

        /// <summary>损坏文件改名保留，避免下一次写入直接覆盖掉用户数据。</summary>
        private void Quarantine(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                string bad = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Move(path, bad);
            }
            catch (Exception)
            {
                // 保留原文件即可，不因为改名失败影响启动。
            }
        }

        public List<NoteItem> GetActive()
        {
            lock (_sync) { return new List<NoteItem>(_notes); }
        }

        public List<NoteItem> GetHistory()
        {
            lock (_sync) { return new List<NoteItem>(_archive); }
        }

        public int CountUndoneTodo()
        {
            lock (_sync)
            {
                int count = 0;
                foreach (NoteItem n in _notes)
                {
                    if (n.IsTodo && !n.IsDone && !n.PendingUndo) count++;
                }
                return count;
            }
        }

        public int CountIdea()
        {
            lock (_sync)
            {
                int count = 0;
                foreach (NoteItem n in _notes)
                {
                    if (n.IsIdea && string.IsNullOrEmpty(n.ArchivedAt)) count++;
                }
                return count;
            }
        }

        public NoteItem Find(string id)
        {
            lock (_sync)
            {
                foreach (NoteItem n in _notes)
                {
                    if (n.Id == id) return n;
                }
                return null;
            }
        }

        public void Add(string text, string type, string sourceWindow)
        {
            Add(text, type, sourceWindow, null);
        }

        /// <summary>新增便签；带 dueAt 的条目按截止时间置顶排序。</summary>
        public void Add(string text, string type, string sourceWindow, string dueAt)
        {
            if (string.IsNullOrEmpty(text)) return;
            lock (_sync)
            {
                NoteItem item = NoteItem.Create(text.Trim(), type, sourceWindow);
                if (!string.IsNullOrEmpty(dueAt)) item.DueAt = dueAt;
                _notes.Insert(0, item);
                SortForDisplay(_notes);
            }
            RaiseChanged();
            Save();
        }

        /// <summary>
        /// 清单显示顺序：带截止时间的置顶、时间早的在前；其余按创建时间倒序。
        /// 灵感也按同一规则参与置顶，避免"下午3点交报表"混进普通待办里。
        /// </summary>
        private static void SortForDisplay(List<NoteItem> list)
        {
            list.Sort(delegate(NoteItem a, NoteItem b)
            {
                bool ad = !string.IsNullOrEmpty(a.DueAt);
                bool bd = !string.IsNullOrEmpty(b.DueAt);
                if (ad && bd)
                    return string.Compare(a.DueAt, b.DueAt, StringComparison.Ordinal);
                if (ad) return -1;
                if (bd) return 1;
                return string.Compare(b.CreatedAt ?? string.Empty, a.CreatedAt ?? string.Empty,
                    StringComparison.Ordinal);
            });
        }

        /// <summary>勾选：进入可撤销窗口，此时尚未写入 completedAt。</summary>
        public void BeginComplete(string id)
        {
            lock (_sync)
            {
                NoteItem n = FindInLock(_notes, id);
                if (n == null || n.IsIdea || n.PendingUndo || n.IsDone) return;
                n.PendingUndo = true;
                n.UndoStartedAt = DateTime.Now;
                n.CheckProgress = 0f;
                n.FadeProgress = 0f;
            }
            RaiseChanged();
        }

        public void UndoComplete(string id)
        {
            lock (_sync)
            {
                NoteItem n = FindInLock(_notes, id);
                if (n == null || !n.PendingUndo) return;
                n.PendingUndo = false;
                n.CheckProgress = 0f;
                n.FadeProgress = 0f;
            }
            RaiseChanged();
        }

        /// <summary>撤销窗口到期：正式完成，移入 archive.json。</summary>
        public List<string> ExpireUndos()
        {
            List<string> expired = new List<string>();
            lock (_sync)
            {
                for (int i = _notes.Count - 1; i >= 0; i--)
                {
                    NoteItem n = _notes[i];
                    if (!n.PendingUndo) continue;
                    if ((DateTime.Now - n.UndoStartedAt).TotalSeconds < UndoSeconds) continue;
                    n.PendingUndo = false;
                    n.CompletedAt = Now();
                    _notes.RemoveAt(i);
                    _archive.Insert(0, n);
                    expired.Add(n.Id);
                }
            }
            if (expired.Count > 0)
            {
                RaiseChanged();
                Save();
            }
            return expired;
        }

        public void ArchiveIdea(string id)
        {
            lock (_sync)
            {
                NoteItem n = FindInLock(_notes, id);
                if (n == null || !n.IsIdea) return;
                n.ArchivedAt = Now();
                _notes.Remove(n);
                _archive.Insert(0, n);
            }
            RaiseChanged();
            Save();
        }

        public void PromoteIdea(string id)
        {
            lock (_sync)
            {
                NoteItem n = FindInLock(_notes, id);
                if (n == null || !n.IsIdea) return;
                n.Type = "todo";
            }
            RaiseChanged();
            Save();
        }

        /// <summary>修改记录文字（双击列表条目编辑）。清单和仓库里的条目都允许改。</summary>
        public bool Rename(string id, string newText)
        {
            string text = (newText ?? string.Empty).Trim();
            if (text.Length == 0) return false;
            bool changed = false;
            lock (_sync)
            {
                NoteItem n = FindInLock(_notes, id);
                if (n == null) n = FindInLock(_archive, id);
                if (n != null && n.Text != text)
                {
                    n.Text = text;
                    changed = true;
                }
            }
            if (changed)
            {
                RaiseChanged();
                Save();
            }
            return changed;
        }

        /// <summary>清单条目直接删除（不进仓库）。供列表面板 Delete 键调用。</summary>
        public void DeleteActive(string id)
        {
            bool removed = false;
            lock (_sync)
            {
                NoteItem n = FindInLock(_notes, id);
                if (n != null)
                {
                    _notes.Remove(n);
                    removed = true;
                }
            }
            if (removed)
            {
                RaiseChanged();
                Save();
            }
        }

        public void DeleteForever(string id)
        {
            bool removed = false;
            lock (_sync)
            {
                NoteItem n = FindInLock(_archive, id);
                if (n != null)
                {
                    _archive.Remove(n);
                    removed = true;
                }
            }
            if (removed)
            {
                RaiseChanged();
                Save();
            }
        }

        public void RestoreFromHistory(string id)
        {
            lock (_sync)
            {
                NoteItem n = FindInLock(_archive, id);
                if (n == null) return;
                _archive.Remove(n);
                n.CompletedAt = null;
                n.ArchivedAt = null;
                n.PendingUndo = false;
                _notes.Insert(0, n);
                SortForDisplay(_notes);
            }
            RaiseChanged();
            Save();
        }

        private static NoteItem FindInLock(List<NoteItem> list, string id)
        {
            foreach (NoteItem n in list)
            {
                if (n.Id == id) return n;
            }
            return null;
        }

        private static string Now()
        {
            return DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
        }

        private void RaiseChanged()
        {
            EventHandler handler = Changed;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private void Save()
        {
            Task.Run(delegate() { Persist(); });
        }

        /// <summary>退出前同步落盘一次，避免后台任务尚未执行完。</summary>
        public void SaveNow()
        {
            Persist();
        }

        private void Persist()
        {
            lock (_writeLock)
            {
                try
                {
                    if (!Directory.Exists(_dir)) Directory.CreateDirectory(_dir);
                    string notesJson;
                    string archiveJson;
                    lock (_sync)
                    {
                        notesJson = JsonHelper.Serialize<List<NoteItem>>(_notes);
                        archiveJson = JsonHelper.Serialize<List<NoteItem>>(_archive);
                    }
                    if (File.Exists(_notesPath)) File.Copy(_notesPath, _bakPath, true);
                    JsonHelper.AtomicWrite(_notesPath, notesJson);
                    JsonHelper.AtomicWrite(_archivePath, archiveJson);
                }
                catch (Exception ex)
                {
                    LastError = "保存失败：" + ex.Message;
                }
            }
        }
    }
}
