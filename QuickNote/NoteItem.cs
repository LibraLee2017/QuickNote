using System;
using System.Runtime.Serialization;

namespace QuickNote
{
    /// <summary>一条便签。对应 notes.json / archive.json 中的对象。</summary>
    [DataContract]
    public class NoteItem
    {
        [DataMember(Name = "id", Order = 0)]
        public string Id { get; set; }

        [DataMember(Name = "text", Order = 1)]
        public string Text { get; set; }

        [DataMember(Name = "type", Order = 2)]
        public string Type { get; set; }

        [DataMember(Name = "createdAt", Order = 3)]
        public string CreatedAt { get; set; }

        [DataMember(Name = "completedAt", Order = 4)]
        public string CompletedAt { get; set; }

        [DataMember(Name = "archivedAt", Order = 5)]
        public string ArchivedAt { get; set; }

        [DataMember(Name = "sourceWindow", Order = 6)]
        public string SourceWindow { get; set; }

        /// <summary>口语化时间识别出的截止时刻（ISO 字符串）；无时间为 null。</summary>
        [DataMember(Name = "dueAt", Order = 7)]
        public string DueAt { get; set; }

        // ---- 以下为运行时状态，不写入 JSON ----

        [IgnoreDataMember]
        public bool IsTodo
        {
            get { return Type != "idea"; }
        }

        [IgnoreDataMember]
        public bool IsIdea
        {
            get { return Type == "idea"; }
        }

        [IgnoreDataMember]
        public bool IsDone
        {
            get { return !string.IsNullOrEmpty(CompletedAt); }
        }

        /// <summary>勾选后进入的可撤销窗口，尚未写入完成时间。</summary>
        [IgnoreDataMember]
        public bool PendingUndo { get; set; }

        /// <summary>进入可撤销窗口的本地时刻（用于倒计时）。</summary>
        [IgnoreDataMember]
        public DateTime UndoStartedAt { get; set; }

        /// <summary>勾选动画进度 0~1。</summary>
        [IgnoreDataMember]
        public float CheckProgress { get; set; }

        /// <summary>划线渐隐进度 0~1。</summary>
        [IgnoreDataMember]
        public float FadeProgress { get; set; }

        public static NoteItem Create(string text, string type, string sourceWindow)
        {
            NoteItem item = new NoteItem();
            item.Id = Guid.NewGuid().ToString("N");
            item.Text = text;
            item.Type = type;
            item.CreatedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
            item.CompletedAt = null;
            item.ArchivedAt = null;
            item.SourceWindow = sourceWindow ?? string.Empty;
            return item;
        }
    }
}
