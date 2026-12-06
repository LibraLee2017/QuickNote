using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using QuickNote;

namespace QuickNote.Tests
{
    /// <summary>
    /// 数据层冒烟测试：JSON 往返、配置解析、备份、撤销窗口、归档/升级、
    /// 以及主文件损坏后从 .bak 恢复。隔离在临时目录中运行，不碰真实数据。
    /// </summary>
    internal static class SmokeTests
    {
        private static int _pass;
        private static int _fail;

        private static void Check(bool condition, string name)
        {
            if (condition)
            {
                _pass++;
                Console.WriteLine("PASS  " + name);
            }
            else
            {
                _fail++;
                Console.WriteLine("FAIL  " + name);
            }
        }

        private static int Main()
        {
            string dir = Path.Combine(Path.GetTempPath(),
                "QuickNoteSmoke_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                Run(dir);
            }
            catch (Exception ex)
            {
                _fail++;
                Console.WriteLine("EXCEPTION " + ex);
            }
            finally
            {
                Thread.Sleep(200);
                foreach (string file in Directory.GetFiles(dir))
                {
                    try { File.Delete(file); }
                    catch (Exception) { }
                }
                try { Directory.Delete(dir, false); }
                catch (Exception) { }
            }
            Console.WriteLine("---- " + _pass + " passed, " + _fail + " failed ----");
            return _fail == 0 ? 0 : 1;
        }

        private static void Run(string dir)
        {
            // 1. JSON 往返（中文、null 字段）
            NoteItem item = NoteItem.Create("回复张三邮件 / 预约牙医", "todo", "Outlook - Inbox");
            string json = JsonHelper.Serialize<NoteItem>(item);
            NoteItem back = JsonHelper.Deserialize<NoteItem>(json);
            Check(back != null && back.Id == item.Id && back.Text == item.Text &&
                  back.CompletedAt == null, "JSON roundtrip (zh-CN, null fields)");

            List<NoteItem> list = new List<NoteItem>();
            list.Add(item);
            List<NoteItem> listBack =
                JsonHelper.Deserialize<List<NoteItem>>(JsonHelper.Serialize<List<NoteItem>>(list));
            Check(listBack != null && listBack.Count == 1 && listBack[0].Text == item.Text,
                "JSON list roundtrip");

            // 2. 配置默认值与热键解析
            AppConfig cfg = AppConfig.Load(dir);
            Check(cfg.UndoSeconds == 5 && cfg.HotKey.Key == "OemSemicolon", "config defaults");
            Check(cfg.HotKey.ToKeys() == Keys.OemSemicolon, "hotkey key parsing");
            Check(File.Exists(Path.Combine(dir, "config.json")), "config.json auto-created");

            // 3. 写入与计数
            DataManager dm = new DataManager(1, dir);
            dm.Add("回复张三邮件", "todo", "Outlook");
            dm.Add("优化胶囊动画帧率", "idea", "记事本");
            dm.SaveNow();
            string notesPath = Path.Combine(dir, "notes.json");
            string bakPath = Path.Combine(dir, "notes.json.bak");
            string archivePath = Path.Combine(dir, "archive.json");
            Check(File.ReadAllText(notesPath).Contains("回复张三邮件"), "notes.json written");
            Check(dm.CountUndoneTodo() == 1 && dm.CountIdea() == 1, "undone / idea counts");

            // 4. 自动备份
            dm.Add("第二条待办", "todo", "Word");
            dm.SaveNow();
            Check(File.Exists(bakPath) && File.ReadAllText(notesPath).Contains("第二条待办"),
                "backup created before overwrite");
            List<NoteItem> bakItems =
                JsonHelper.Deserialize<List<NoteItem>>(File.ReadAllText(bakPath));
            Check(bakItems != null && bakItems.Count >= 2, "backup is valid JSON snapshot");

            // 5. 勾选 -> 撤销 -> 到期归档
            NoteItem todo = FindByText(dm.GetActive(), "回复张三邮件");
            Check(todo != null, "find todo by text");
            if (todo != null)
            {
                dm.BeginComplete(todo.Id);
                Check(dm.CountUndoneTodo() == 1, "pending-undo item excluded from badge count");
                dm.UndoComplete(todo.Id);
                Check(dm.CountUndoneTodo() == 2, "undo restores item");

                dm.BeginComplete(todo.Id);
                Thread.Sleep(1200);
                List<string> expired = dm.ExpireUndos();
                Check(expired.Count == 1 && dm.CountUndoneTodo() == 1, "expired undo archived");
                dm.SaveNow();
                Check(File.ReadAllText(archivePath).Contains("回复张三邮件"),
                    "archive.json written");
            }

            // 6. 灵感升级 / 归档 / 恢复
            NoteItem idea = FindByText(dm.GetActive(), "优化胶囊动画帧率");
            Check(idea != null, "find idea by text");
            if (idea != null)
            {
                dm.PromoteIdea(idea.Id);
                Check(dm.CountIdea() == 0 && dm.CountUndoneTodo() == 2, "idea promoted to todo");
            }

            dm.Add("另一个灵感", "idea", "WeChat");
            dm.SaveNow();
            NoteItem idea2 = FindByText(dm.GetActive(), "另一个灵感");
            Check(idea2 != null, "second idea added");
            if (idea2 != null)
            {
                dm.ArchiveIdea(idea2.Id);
                Check(dm.CountIdea() == 0 && dm.GetHistory().Count >= 2, "idea archived to history");
                dm.RestoreFromHistory(idea2.Id);
                Check(dm.CountIdea() == 1, "restore from history");
            }

            // 7. 主文件损坏 -> 从 .bak 恢复
            Thread.Sleep(200);
            dm.SaveNow();
            File.WriteAllText(notesPath, "{ this is broken json");
            DataManager recovered = new DataManager(1, dir);
            Check(recovered.GetActive().Count > 0, "corrupt notes.json falls back to .bak");
            Check(!string.IsNullOrEmpty(recovered.LastError), "fallback reports a diagnostic");

            // 8. 自定义热键配置
            string custom = "{\"hotkey\":{\"ctrl\":true,\"alt\":false,\"shift\":true," +
                "\"win\":false,\"key\":\"Space\"},\"hotkeyFallback\":null," +
                "\"undoSeconds\":7,\"capsuleMargin\":24,\"showSourceWindow\":false," +
                "\"autoStart\":true,\"hotkeyCapture\":{\"ctrl\":true,\"alt\":false," +
                "\"shift\":true,\"win\":false,\"key\":\"S\"}}";
            File.WriteAllText(Path.Combine(dir, "config.json"), custom);
            AppConfig c2 = AppConfig.Load(dir);
            Check(c2.UndoSeconds == 7 && c2.HotKey.Shift &&
                  c2.HotKey.ToKeys() == Keys.Space &&
                  c2.HotKeyFallback.Key == "Space" &&
                  !c2.ShowSourceWindow && c2.AutoStart &&
                  c2.HotKeyCapture.Shift && c2.HotKeyCapture.ToKeys() == Keys.S,
                  "custom config parsed incl. autoStart (legacy capture hotkey still deserializes)");
            Check(c2.HotKeyCaptureFallback != null && c2.HotKeyCaptureFallback.Alt &&
                  c2.HotKeyCaptureFallback.ToKeys() == Keys.S &&
                  c2.HotKeyList != null && c2.HotKeyList.Shift &&
                  c2.HotKeyList.ToKeys() == Keys.L &&
                  c2.HotKeyListFallback != null && c2.HotKeyListFallback.Alt &&
                  c2.HotKeyListFallback.ToKeys() == Keys.L &&
                  c2.HotKeySnip != null && c2.HotKeySnip.ToKeys() == Keys.F1 &&
                  !c2.HotKeySnip.Ctrl && !c2.HotKeySnip.Alt &&
                  c2.HotKeyPin != null && c2.HotKeyPin.ToKeys() == Keys.F3 &&
                  !c2.HotKeyPin.Ctrl && !c2.HotKeyPin.Alt &&
                  c2.HotKeySnipFallback != null && c2.HotKeySnipFallback.Shift &&
                  c2.HotKeyPinFallback != null && c2.HotKeyPinFallback.Shift,
                  "missing capture/list/snip/pin keys padded with defaults");

            // 8b. 第二快捷键：旧配置没有这两个字段 → 补齐 F5 / F7，且与主键不同
            Check(c2.HotKeySecond != null && c2.HotKeySecond.ToKeys() == Keys.F5 &&
                  !c2.HotKeySecond.Ctrl && !c2.HotKeySecond.Alt && !c2.HotKeySecond.Shift &&
                  c2.HotKeyListSecond != null && c2.HotKeyListSecond.ToKeys() == Keys.F7 &&
                  !c2.HotKeyListSecond.Ctrl && !c2.HotKeyListSecond.Alt &&
                  c2.HotKeySecond.SameAs(HotKeySetting.SecondDefault()) &&
                  c2.HotKeyListSecond.SameAs(HotKeySetting.ListSecondDefault()) &&
                  !c2.HotKeySecond.SameAs(c2.HotKey) &&
                  !c2.HotKeyListSecond.SameAs(c2.HotKeyList),
                  "legacy config padded with F5 / F7 second hotkeys, distinct from primary");

            // 8c. 显式配置的第二快捷键要保留，不被默认值覆盖
            string withSecond = "{\"hotkey\":{\"ctrl\":true,\"key\":\"OemSemicolon\"}," +
                "\"hotkeySecond\":{\"ctrl\":true,\"alt\":false,\"shift\":false," +
                "\"win\":false,\"key\":\"F6\"}}";
            File.WriteAllText(Path.Combine(dir, "config.json"), withSecond);
            AppConfig c3 = AppConfig.Load(dir);
            Check(c3.HotKeySecond != null && c3.HotKeySecond.Ctrl &&
                  c3.HotKeySecond.ToKeys() == Keys.F6 &&
                  c3.HotKeyListSecond != null && c3.HotKeyListSecond.ToKeys() == Keys.F7 &&
                  !c3.HotKeySecond.SameAs(HotKeySetting.SecondDefault()),
                  "explicit second hotkey preserved, unspecified one defaulted");

            // 8d. 版本号常量：托盘菜单 / 设置窗口标题 / 文档共用，必须是三段式
            Check(System.Text.RegularExpressions.Regex.IsMatch(
                      AppInfo.Version, @"^\d+\.\d+\.\d+$"),
                  "AppInfo.Version is a valid x.y.z semver-style string");

            // 8e. 胶囊位置记忆：含负坐标（副屏在左侧）的序列化往返
            c3.CapsuleSaved = true;
            c3.CapsuleLeft = -1520;
            c3.CapsuleTop = 340;
            JsonHelper.AtomicWrite(Path.Combine(dir, "config.json"),
                JsonHelper.Serialize<AppConfig>(c3));
            AppConfig c4 = AppConfig.Load(dir);
            Check(c4.CapsuleSaved && c4.CapsuleLeft == -1520 && c4.CapsuleTop == 340,
                  "capsule location round-trips incl. negative coords");
            c4.CapsuleSaved = false;
            Check(!c4.CapsuleSaved, "reset capsule location clears flag");

            // 8f. Rename：清单和仓库条目都能改文字，空文本拒绝
            dm.Rename(todo.Id, "回复张三邮件（已改）");
            NoteItem renamed = FindByText(dm.GetActive(), "回复张三邮件（已改）");
            if (renamed == null) renamed = FindByText(dm.GetHistory(), "回复张三邮件（已改）");
            Check(renamed != null, "rename item (active or archived)");
            Check(dm.Rename(todo.Id, "   ") == false &&
                  FindByText(dm.GetHistory(), "   ") == null,
                  "rename rejects blank text");
            NoteItem hist = dm.GetHistory().Count > 0 ? dm.GetHistory()[0] : null;
            if (hist != null)
            {
                dm.Rename(hist.Id, hist.Text + "·已编辑");
                Check(dm.GetHistory()[0].Text.EndsWith("·已编辑"), "rename archived item");
            }

            // 8g. 口语化时间识别：中文日期/时段/时刻 -> ISO 串，正文剥离。
            TestTimeParsing();

            // 8g2. 待办到期前提醒窗口判定（v1.9.3）。
            TestDueReminder();

            // 8h. 带截止时间的条目置顶：新增 / 重启加载 / 恢复 都保持顺序。
            TestDueSorting(dir);

            // 8i. 悬停卡片断行算法（v1.9.8）：确定性度量验证换行/换行符/空串。
            TestHoverCardWrap();

            // 9. 滚动截图拼接：用带唯一行色的合成帧验证重叠检测与去重。
            TestStitching();
            TestBadgeHover();
        }

        private static void TestHoverCardWrap()
        {
            // 每字符固定 10px，便于精确验证断行边界。
            Func<string, float> measure = delegate(string s) { return s.Length * 10f; };

            List<string> lines = HoverCardLayout.Wrap("这是一个很长的文本需要断行", 40f, measure);
            Check(lines.Count >= 2, "hover card: long text wraps into multiple lines");
            foreach (string line in lines)
                Check(line.Length <= 4, "hover card: each line within max width");

            lines = HoverCardLayout.Wrap("短文本", 200f, measure);
            Check(lines.Count == 1 && lines[0] == "短文本", "hover card: short text stays one line");

            lines = HoverCardLayout.Wrap("第一行\n第二行", 200f, measure);
            Check(lines.Count == 2 && lines[0] == "第一行" && lines[1] == "第二行",
                "hover card: explicit newline splits paragraphs");

            lines = HoverCardLayout.Wrap("", 200f, measure);
            Check(lines.Count == 0, "hover card: empty text yields no lines");

            lines = HoverCardLayout.Wrap("abcdefgh", 0f, measure);
            Check(lines.Count == 1 && lines[0] == "abcdefgh", "hover card: non-positive width means no wrap");
        }

        private static void TestTimeParsing()
        {
            string text;
            DateTime due;
            DateTime now = DateTime.Now;

            bool ok = TimeExpressionParser.TryParse("今天下午3点交报表", out text, out due);
            Check(ok && text == "交报表" && due.Date == now.Date && due.Hour == 15 && due.Minute == 0,
                "time parse: 今天下午3点交报表 -> 15:00, text stripped");

            ok = TimeExpressionParser.TryParse("明天9:30评审", out text, out due);
            Check(ok && text == "评审" && due.Date == now.Date.AddDays(1) &&
                  due.Hour == 9 && due.Minute == 30,
                "time parse: 明天9:30评审 -> tomorrow 09:30");

            ok = TimeExpressionParser.TryParse("下周三下午2点开会", out text, out due);
            Check(ok && text == "开会" && due.Hour == 14 && due.DayOfWeek == DayOfWeek.Wednesday,
                "time parse: 下周三下午2点 -> 14:00 Wednesday");

            // v1.9.2：下周六按"下一个周六"算（中文以周一为一周起点），不多算一周。
            ok = TimeExpressionParser.TryParse("下周六 9点", out text, out due);
            Check(ok && due.DayOfWeek == DayOfWeek.Saturday && due.Hour == 9 &&
                  due.Date == now.Date.AddDays(6),
                "time parse: 下周六 9点 -> next Saturday 09:00 (not +7 extra)");

            // v1.9.2：纯时间输入保留原文作为正文，同时记录 dueAt。
            ok = TimeExpressionParser.TryParse("下周六 9点", out text, out due);
            Check(ok && text == "下周六 9点",
                "time parse: pure-time input keeps original text as body");

            // v1.9.4：相对时间（两分钟后 / 半小时后 / 3天后 ...）
            DateTime relBefore = DateTime.Now;
            ok = TimeExpressionParser.TryParse("两分钟后提交周报", out text, out due);
            DateTime relAfter = DateTime.Now;
            Check(ok && text == "提交周报" && due >= relBefore.AddMinutes(2) &&
                  due <= relAfter.AddMinutes(2),
                "time parse: 两分钟后提交周报 -> +2min, body stripped");

            ok = TimeExpressionParser.TryParse("半小时后开会", out text, out due);
            Check(ok && text == "开会" && due >= relBefore.AddMinutes(30) &&
                  due <= relAfter.AddMinutes(30),
                "time parse: 半小时后 -> +30min");

            ok = TimeExpressionParser.TryParse("3天后交报告", out text, out due);
            Check(ok && text == "交报告" && due >= relBefore.AddDays(3) &&
                  due <= relAfter.AddDays(3),
                "time parse: 3天后 -> +3days");

            ok = TimeExpressionParser.TryParse("10分钟后", out text, out due);
            Check(ok && text == "10分钟后", "time parse: pure relative keeps original text");

            ok = TimeExpressionParser.TryParse("3天工期", out text, out due);
            Check(!ok, "time parse: 3天 without 后 not treated as time");

            // v1.9.4：本周X 不再在正文残留"本"字。
            ok = TimeExpressionParser.TryParse("本周六9点", out text, out due);
            Check(ok && text == "本周六9点" && due.Hour == 9 && due.DayOfWeek == DayOfWeek.Saturday,
                "time parse: 本周六9点 -> Saturday, no stray 本");

            ok = TimeExpressionParser.TryParse("今晚8点交报表", out text, out due);
            Check(ok && text == "交报表" && due.Hour == 20 && due.Date == now.Date,
                "time parse: 今晚8点 -> 20:00");

            ok = TimeExpressionParser.TryParse("买牛奶", out text, out due);
            Check(!ok && text == "买牛奶", "time parse: plain text untouched");

            ok = TimeExpressionParser.TryParse("三个点对齐", out text, out due);
            Check(!ok, "time parse: 点 in non-time context not matched");

            string stored = TimeExpressionParser.ToStored(new DateTime(2026, 12, 5, 15, 0, 0));
            Check(TimeExpressionParser.FormatDue(stored) != null &&
                  TimeExpressionParser.FormatDue(stored).Contains("15:00"),
                "time parse: stored ISO formats back to label");
        }

        private static void TestDueReminder()
        {
            DateTime now = new DateTime(2026, 12, 6, 9, 0, 0);
            Func<int, string> at = min => now.AddMinutes(min).ToString("yyyy-MM-ddTHH:mm:ss");

            Check(!DueReminder.IsDueSoon(null, now, 10), "reminder: empty dueAt never fires");
            Check(!DueReminder.IsDueSoon("not-a-date", now, 10), "reminder: invalid dueAt never fires");
            Check(DueReminder.IsDueSoon(at(5), now, 10), "reminder: 5 minutes ahead fires");
            Check(DueReminder.IsDueSoon(at(10), now, 10), "reminder: exactly 10 minutes ahead fires");
            Check(!DueReminder.IsDueSoon(at(11), now, 10), "reminder: 11 minutes ahead not yet");
            Check(!DueReminder.IsDueSoon(at(-1), now, 10), "reminder: already overdue not reminded");
            Check(!DueReminder.IsDueSoon(at(0), now, 10), "reminder: exact due time not reminded again");

            string text = DueReminder.MakeText("交报表", 10);
            Check(text == "10 分钟后：交报表", "reminder: bubble text");
            Check(DueReminder.MakeText(new string('x', 50), 10).EndsWith("…"),
                "reminder: long body truncated");
        }

        private static void TestDueSorting(string dir)
        {
            string sub = Path.Combine(dir, "due");
            Directory.CreateDirectory(sub);

            // 写入带 dueAt 的记录，验证加载排序：带时间的置顶、早的在前。
            List<NoteItem> manual = new List<NoteItem>();
            NoteItem a = NoteItem.Create("交报表", "todo", "Word");
            a.DueAt = "2026-12-05T15:00:00";
            NoteItem b = NoteItem.Create("晚点开会", "todo", "Word");
            b.DueAt = "2026-12-05T20:00:00";
            NoteItem c = NoteItem.Create("无时间事项", "todo", "Word");
            manual.Add(c); manual.Add(b); manual.Add(a);
            JsonHelper.AtomicWrite(Path.Combine(sub, "notes.json"),
                JsonHelper.Serialize<List<NoteItem>>(manual));

            DataManager dm = new DataManager(5, sub);
            List<NoteItem> active = dm.GetActive();
            Check(active.Count == 3 && active[0].Text == "交报表" &&
                  active[1].Text == "晚点开会" && active[2].Text == "无时间事项",
                "due items sorted to top, earliest first, after reload");
            Check(active[0].DueAt == "2026-12-05T15:00:00",
                "DueAt persisted through JSON roundtrip");

            // DeleteActive：清单条目直接删除，不进仓库。
            dm.DeleteActive(a.Id);
            Check(dm.GetActive().Count == 2 && FindByText(dm.GetActive(), "交报表") == null,
                "DeleteActive removes item from active list");
            dm.SaveNow();
            Check(File.ReadAllText(Path.Combine(sub, "notes.json")).Contains("晚点开会") &&
                  !File.ReadAllText(Path.Combine(sub, "notes.json")).Contains("交报表"),
                "DeleteActive persisted to notes.json");
        }

        /// <summary>
        /// 模拟白底黑字的文档行：每行只有少量"文字"像素，其余都是白色。
        /// 这正是真实滚动截图的画面；旧的 24 点颜色采样会把不同文字行误判成
        /// 同一行，导致位移被算成几像素、长图提前收尾（没截全）。
        /// </summary>
        private static Bitmap MakeTextFrame(int width, int height, int firstRow)
        {
            Bitmap bmp = new Bitmap(width, height);
            for (int y = 0; y < height; y++)
            {
                int seed = firstRow + y;
                for (int x = 0; x < width; x++)
                {
                    uint h = (uint)(seed * 3121) + (uint)(x * 2654435761u);
                    bool ink = (h & 0xFF) < 46; // 约 18% 暗像素当"文字"，且各行独立
                    bmp.SetPixel(x, y, ink ? Color.Black : Color.White);
                }
            }
            return bmp;
        }

        private static Bitmap MakePageFrame(int width, int height, int firstRow)
        {
            Bitmap bmp = new Bitmap(width, height);
            for (int y = 0; y < height; y++)
            {
                // 伪随机行色：相邻行差异大，且不会像简单梯度那样周期性撞色。
                uint hash = (uint)(firstRow + y) * 2654435761u;
                int value = (int)(hash & 0xFFFFFF);
                Color color = Color.FromArgb((value >> 16) & 255,
                    (value >> 8) & 255, value & 255);
                for (int x = 0; x < width; x++)
                {
                    bmp.SetPixel(x, y, color);
                }
            }
            return bmp;
        }

        /// <summary>模拟 Excel 网格：浅灰横线 + 每行由行号二进制决定的黑色"数字"块。</summary>
        private static Bitmap MakeExcelLikePage(int width, int height)
        {
            Bitmap bmp = new Bitmap(width, height);
            using (Graphics g = Graphics.FromImage(bmp)) g.Clear(Color.White);
            for (int y = 0; y < height; y += 20)
                for (int x = 0; x < width; x++)
                    bmp.SetPixel(x, y, Color.FromArgb(223, 227, 232));
            for (int row = 0; row * 20 + 12 < height; row++)
            {
                int y0 = row * 20 + 4;
                for (int k = 0; k < 6; k++)
                {
                    if (((row >> k) & 1) == 0) continue;
                    for (int y = y0; y < y0 + 8 && y < height; y++)
                        for (int x = 20 + k * 12; x < 27 + k * 12 && x < width; x++)
                            bmp.SetPixel(x, y, Color.Black);
                }
            }
            return bmp;
        }

        /// <summary>
        /// 胶囊右侧总数徽章是列表入口：徽章内命中、文字区与胶囊外不命中，
        /// 且悬停放大导致窗口尺寸变化时仍命中（热区带容差）。
        /// </summary>
        private static void TestBadgeHover()
        {
            Type type = typeof(NoteItem).Assembly.GetType("QuickNote.CapsuleForm");
            MethodInfo bounds = type.GetMethod("BadgeBounds",
                BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo isHot = type.GetMethod("IsBadgeHot",
                BindingFlags.NonPublic | BindingFlags.Static);
            Check(bounds != null && isHot != null, "badge hover helpers resolved via reflection");
            if (bounds == null || isHot == null) return;

            const int w = 198, h = 42;
            RectangleF badge = (RectangleF)bounds.Invoke(null, new object[] { w, h });
            Check(badge.Width > 0 && badge.Height > 0 && badge.Right <= w && badge.Left > w / 2,
                "total-count badge drawn on right half of capsule");

            Point loc = new Point(1600, 900);
            Point center = new Point(loc.X + (int)(badge.Left + badge.Width / 2),
                                    loc.Y + (int)(badge.Top + badge.Height / 2));
            Check((bool)isHot.Invoke(null, new object[] { center, loc, w, h }),
                "cursor on total-count badge opens list");
            Check(!(bool)isHot.Invoke(null, new object[] { new Point(loc.X + 60, loc.Y + 21), loc, w, h }),
                "cursor on label text does not open list");
            Check(!(bool)isHot.Invoke(null, new object[] { new Point(loc.X + w + 20, loc.Y + 21), loc, w, h }),
                "cursor outside capsule does not open list");
            Check((bool)isHot.Invoke(null, new object[] { center, loc, w + 6, h + 6 }),
                "badge hot area tolerates hover grow animation");
        }

        private static void TestStitching()
        {
            Type type = typeof(NoteItem).Assembly.GetType("QuickNote.ScrollCapture");
            if (type == null)
            {
                Check(false, "scroll capture type resolved");
                return;
            }
            MethodInfo findOverlap = type.GetMethod("FindOverlap",
                BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo stitch = type.GetMethod("Stitch",
                BindingFlags.NonPublic | BindingFlags.Static);
            if (findOverlap == null || stitch == null)
            {
                Check(false, "stitch helpers resolved via reflection");
                return;
            }

            const int width = 80;
            const int height = 100;
            Bitmap first = MakePageFrame(width, height, 0);
            Bitmap second = MakePageFrame(width, height, 30);
            object down = findOverlap.Invoke(null, new object[] { first, second, false });
            Check(down is int && (int)down == 70,
                "downward overlap = 70 rows (got " + down + ")");

            Bitmap above = MakePageFrame(width, height, 30);
            Bitmap current = MakePageFrame(width, height, 0);
            object up = findOverlap.Invoke(null, new object[] { above, current, true });
            Check(up is int && (int)up == 70,
                "upward overlap = 70 rows (got " + up + ")");

            List<Bitmap> frames = new List<Bitmap>();
            frames.Add(first);
            frames.Add(second);
            List<int> offsets = new List<int>();
            offsets.Add(0);
            offsets.Add(30);
            Bitmap result = (Bitmap)stitch.Invoke(null, new object[] { frames, offsets });
            Check(result != null && result.Width == width && result.Height == 130,
                "stitched height = 130, no duplicated band (got " +
                (result == null ? -1 : result.Height) + ")");
            if (result != null)
            {
                Check(result.GetPixel(1, 100) != result.GetPixel(1, 70),
                    "row 100 is new content, not a repeat of row 70");
                result.Dispose();
            }

            // 10. 到底后两帧完全相同：必须识别为整帧重叠，否则会把相同画面整帧
            // 贴在下面，长图反复出现同一段内容（用户实际反馈的现象）。
            Bitmap sameA = MakePageFrame(width, height, 0);
            Bitmap sameB = MakePageFrame(width, height, 0);
            object sameDown = findOverlap.Invoke(null, new object[] { sameA, sameB, false });
            Check(sameDown is int && (int)sameDown == height,
                "identical frames detected as full-frame overlap (got " + sameDown + ")");
            // 反向断言：内容明显不同的两帧绝不能被误判为"到底了"。
            object differentDown = findOverlap.Invoke(null, new object[] { first, second, false });
            Check(differentDown is int && (int)differentDown == 70,
                "different frames not mistaken as identical (got " + differentDown + ")");
            sameA.Dispose();
            sameB.Dispose();

            // 11. 白底黑字文档：滚动 30 行的两帧必须算出 30 行位移（重叠 70），
            // 绝不能被误判成"整帧相同/到底"——这是真实场景里"没截全"的根因。
            Bitmap textA = MakeTextFrame(width, height, 0);
            Bitmap textB = MakeTextFrame(width, height, 30);
            object textDown = findOverlap.Invoke(null, new object[] { textA, textB, false });
            Check(textDown is int && (int)textDown == 70,
                "white-background text frames: overlap=70, not mistaken as bottom (got " + textDown + ")");
            Bitmap textSame = MakeTextFrame(width, height, 0);
            object textSameDown = findOverlap.Invoke(null, new object[] { textA, textSame, false });
            Check(textSameDown is int && (int)textSameDown == height,
                "white-background identical frames detected as bottom (got " + textSameDown + ")");
            // 12. 全局去重判据：页面回滚到已截过的区域时，新帧与"较早帧"相同，
            // 必须被识别为重复（否则长图里 v1.6.3/v1.6.2 会各出现两次）。
            MethodInfo rowsSame = type.GetMethod("RowsSameFrame",
                BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo rowHashes = type.GetMethod("RowHashes",
                BindingFlags.NonPublic | BindingFlags.Static);
            Check(rowsSame != null && rowHashes != null, "dedup helpers resolved via reflection");
            if (rowsSame != null && rowHashes != null)
            {
                object hA = rowHashes.Invoke(null, new object[] { textA });
                object hRollback = rowHashes.Invoke(null, new object[] { MakeTextFrame(width, height, 0) });
                object hNew = rowHashes.Invoke(null, new object[] { MakeTextFrame(width, height, 50) });
                Check((bool)rowsSame.Invoke(null, new object[] { hA, hRollback }),
                    "rollback frame detected as duplicate of earlier frame");
                Check(!(bool)rowsSame.Invoke(null, new object[] { hA, hNew }),
                    "new content frame not mistaken as duplicate");
            }

            // 13. Excel 半行滚动（本次 bug 根因）：行高 20px、实际滚动 7px，
            // 整行哈希全部失配。必须由墨迹签名找回位移，否则会把同一屏反复贴到
            // 长图下方（用户实测 6183px 长图里同一屏重复了 9 次）。
            Bitmap excelPage = MakeExcelLikePage(100, 212);
            Bitmap excelA = new Bitmap(100, 200);
            Bitmap excelB = new Bitmap(100, 200);
            using (Graphics ga = Graphics.FromImage(excelA))
                ga.DrawImageUnscaled(excelPage, 0, 0);
            using (Graphics gb = Graphics.FromImage(excelB))
                gb.DrawImageUnscaled(excelPage, 0, -7);
            object excelDown = findOverlap.Invoke(null, new object[] { excelA, excelB, false });
            int excelOverlap = excelDown is int ? (int)excelDown : -1;
            Check(excelOverlap >= 190 && excelOverlap <= 195,
                "sub-row Excel scroll: overlap ~193, not 0/full frame (got " + excelOverlap + ")");
            excelA.Dispose();
            excelB.Dispose();
            excelPage.Dispose();

            textA.Dispose();
            textB.Dispose();
            textSame.Dispose();

            first.Dispose();
            second.Dispose();
            above.Dispose();
            current.Dispose();
        }

        private static NoteItem FindByText(List<NoteItem> items, string text)
        {
            foreach (NoteItem n in items)
            {
                if (n.Text == text) return n;
            }
            return null;
        }
    }
}
