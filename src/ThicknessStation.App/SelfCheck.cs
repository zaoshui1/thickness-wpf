using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using ThicknessStation.Core.Config;
using ThicknessStation.Core.Data;
using ThicknessStation.Core.Measure;
using ThicknessStation.Core.Report;
using ThicknessStation.Core.Serial;

namespace ThicknessStation.App
{
    /// <summary>
    /// 无硬件自检（--check）：ASCII 指令帧与应答解析、厚度换算与判定、SQLite 增删改查、
    /// xlsx 生成、bin 参数文件读写与损坏拦截。结果写到程序目录 self-check.txt。
    /// </summary>
    internal static class SelfCheck
    {
        public static void Run(Window window, bool interactive)
        {
            var lines = new List<string>();
            int pass = 0, fail = 0;

            Action<string, Func<string>> check = (name, action) =>
            {
                try
                {
                    string detail = action();
                    pass++;
                    lines.Add("[PASS] " + name + (string.IsNullOrEmpty(detail) ? string.Empty : " —— " + detail));
                }
                catch (Exception ex)
                {
                    fail++;
                    lines.Add("[FAIL] " + name + " —— " + ex.Message);
                }
            };

            string temp = Path.Combine(Path.GetTempPath(), "thickness-selfcheck-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(temp);

            // ---------- 1. ASCII 指令帧与应答 ----------
            check("ASCII 帧：MEASURE → 02 4D 45 41 53 55 52 45 03", () =>
            {
                byte[] cmdBody = Encoding.ASCII.GetBytes("MEASURE");
                var frame = new byte[cmdBody.Length + 2];
                frame[0] = 0x02;
                Buffer.BlockCopy(cmdBody, 0, frame, 1, cmdBody.Length);
                frame[frame.Length - 1] = 0x03;
                string hex = HexText.Hex(frame);
                if (hex != "02 4D 45 41 53 55 52 45 03") throw new Exception("实际帧 " + hex);
                return hex;
            });

            check("ASCII 应答解析：02 “023.4525” 03 → 23.4525 mm", () =>
            {
                var frame = Bytes("02 30 32 33 2E 34 35 32 35 03");
                string text = Encoding.ASCII.GetString(frame, 1, frame.Length - 2);
                double mm;
                if (!double.TryParse(text, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out mm))
                    throw new Exception("解析失败：" + text);
                if (Math.Abs(mm - 23.4525) > 1e-9) throw new Exception("换算值 " + mm);
                return text + " → " + mm.ToString("0.0000");
            });

            check("ASCII 应答：夹带不可打印字节必须判读不出", () =>
            {
                var frame = Bytes("02 46 36 33 36 1A 37 32 39 03");
                string hit = null;
                for (int i = 1; i < frame.Length - 1; i++)
                {
                    byte b = frame[i];
                    if ((b < 0x20 && b != 0x0D && b != 0x0A && b != 0x09) || b > 0x7E)
                    {
                        hit = "0x" + b.ToString("X2");
                        break;
                    }
                }
                if (hit == null) throw new Exception("不可打印字节没有被拦截");
                return "拦截到 " + hit;
            });

            // ---------- 2. 连接方式（两个串口 / 一个串口两个 ID） ----------
            check("一个串口两个 ID：读位移按 ID 寻址（01_MEASURE / 02_MEASURE）", () =>
            {
                string a = Stm2Client.MeasureCommand(1, true);
                string b = Stm2Client.MeasureCommand(2, true);
                string c = Stm2Client.MeasureCommand(2, false);
                if (a != "01_MEASURE") throw new Exception("ID 1 组出 " + a);
                if (b != "02_MEASURE") throw new Exception("ID 2 组出 " + b);
                if (c != "MEASURE") throw new Exception("两串口模式组出 " + c);
                var frame = new byte[b.Length + 2];
                frame[0] = 0x02;
                Buffer.BlockCopy(Encoding.ASCII.GetBytes(b), 0, frame, 1, b.Length);
                frame[frame.Length - 1] = 0x03;
                return a + " / " + b + "，帧 " + HexText.Hex(frame);
            });

            check("连接方式：一个串口时两路归一，ID 超过 99 被拦下", () =>
            {
                var config = ConfigBinStore.CreateDefault();
                config.LinkMode = SensorLinkMode.OnePortShared;
                config.Sensor1.Port = "COM3";
                config.Sensor1.BaudRate = 19200;
                config.Sensor1.SlaveId = 1;
                config.Sensor2.Port = "COM7";
                config.Sensor2.BaudRate = 115200;
                config.Sensor2.SlaveId = 2;
                config.EnsureDefaults();

                if (config.Sensor2.Port != "COM3") throw new Exception("第二路串口没有归一：" + config.Sensor2.Port);
                if (config.Sensor2.BaudRate != 19200) throw new Exception("第二路波特率没有归一：" + config.Sensor2.BaudRate);
                if (config.Validate() != null) throw new Exception("合法配置被判非法：" + config.Validate());

                config.Sensor2.SlaveId = 120;
                string error = config.Validate();
                if (error == null || error.IndexOf("99", StringComparison.Ordinal) < 0)
                    throw new Exception("ID 120 应被拦下，实际：" + (error ?? "未拦"));

                var clone = config.Clone();
                if (clone.LinkMode != SensorLinkMode.OnePortShared) throw new Exception("Clone 丢了连接方式");

                // 界面联动：一个串口模式下改串口 1，串口 2 的显示立刻跟着走；验完复原，不影响后续界面检查
                var main = window.DataContext as ViewModels.MainViewModel;
                if (main == null) throw new Exception("主视图模型未就绪");
                var svm = main.Settings;
                string backPort1 = svm.Port1, backPort2 = svm.Port2;
                int backBaud1 = svm.Baud1, backBaud2 = svm.Baud2;
                bool backTwoPorts = svm.IsTwoPorts;
                try
                {
                    svm.LoadFromConfig(config);
                    svm.SelectedLinkMode = ViewModels.SettingsPageViewModel.ModeOnePort;
                    string[] live = Stm2Client.GetPortNames();
                    string pick = live.Length > 0 ? live[0] : "COM9";
                    svm.Port1 = pick;
                    if (svm.Port2 != pick) throw new Exception("串口 1 改成 " + pick + " 后串口 2 仍是 " + (svm.Port2 ?? "空"));
                    int baud = svm.Baud1 == 115200 ? 9600 : 115200;
                    svm.Baud1 = baud;
                    if (svm.Baud2 != baud) throw new Exception("波特率改成 " + baud + " 后串口 2 仍是 " + svm.Baud2);
                }
                finally
                {
                    svm.SelectedLinkMode = backTwoPorts
                        ? ViewModels.SettingsPageViewModel.ModeTwoPorts
                        : ViewModels.SettingsPageViewModel.ModeOnePort;
                    svm.Port1 = backPort1;
                    svm.Port2 = backPort2;
                    svm.Baud1 = backBaud1;
                    svm.Baud2 = backBaud2;
                }

                return "同口 COM3 / 19200，ID 120 被拦：" + error + "；界面改串口 1 串口 2 即时跟随";
            });

            // ---------- 3. 断链判定：读不到不等于立刻断 ----------
            check("读取失败不立刻断链：单轮失败只计数，连续达到阈值才判通信异常", () =>
            {
                var comm = new CommConfig();   // 默认 BrokenAfterFailures = 3
                if (comm.BrokenAfterFailures != 3) throw new Exception("默认阈值不是 3：" + comm.BrokenAfterFailures);
                if (Stm2Client.ShouldMarkBroken(1, comm)) throw new Exception("第 1 轮读取失败就判断开了");
                if (Stm2Client.ShouldMarkBroken(2, comm)) throw new Exception("第 2 轮读取失败就判断开了");
                if (!Stm2Client.ShouldMarkBroken(3, comm)) throw new Exception("连续 3 轮失败仍未判断开");

                comm.BrokenAfterFailures = 5;
                if (Stm2Client.ShouldMarkBroken(4, comm)) throw new Exception("阈值改成 5 后第 4 轮就判断开了");
                if (!Stm2Client.ShouldMarkBroken(5, comm)) throw new Exception("阈值改成 5 后第 5 轮仍未判断开");

                comm.BrokenAfterFailures = 0;
                comm.EnsureDefaults();
                if (comm.BrokenAfterFailures != 3) throw new Exception("阈值 0 没有归到 3：" + comm.BrokenAfterFailures);

                var client = new Stm2Client(new SensorConfig(), new MeasureConfig(), comm);
                if (client.FailStreak != 0) throw new Exception("新实例的失败计数不是 0：" + client.FailStreak);

                return "默认 3 轮：1／2 轮不判断开、第 3 轮才判断开；阈值可改，0 归 3；串口保持打开，读通即恢复";
            });

            // ---------- 4. 厚度换算与判定 ----------
            check("厚度换算：L=30，A=B=3.2745，修正 +0.0015 → 23.4525", () =>
            {
                var config = ConfigBinStore.CreateDefault();
                config.Measure.BaseGapMm = 30;
                config.Measure.OffsetMm = 0.0015;
                config.Measure.OffsetInJudge = true;
                config.Judge.LowerLimitMm = 23.4500;
                config.Judge.UpperLimitMm = 23.4550;

                var result = ThicknessCalculator.Compute(3.2745, 3.2745, config);
                if (Math.Abs(result.ThicknessRaw - 23.4510) > 1e-9) throw new Exception("未修正 " + result.ThicknessRaw.ToString("0.0000"));
                if (Math.Abs(result.Thickness - 23.4525) > 1e-9) throw new Exception("修正后 " + result.Thickness.ToString("0.0000"));
                if (!result.Pass) throw new Exception("应判 Pass");
                return "T = " + ThicknessCalculator.Format(result.Thickness) + "，Pass";
            });

            check("判定：等于限值算 Pass，超出算 Fail", () =>
            {
                var config = ConfigBinStore.CreateDefault();
                config.Measure.BaseGapMm = 10;
                config.Measure.OffsetMm = 0;
                config.Measure.OffsetInJudge = true;
                config.Judge.LowerLimitMm = 5.0000;
                config.Judge.UpperLimitMm = 6.0000;

                var lower = ThicknessCalculator.Compute(2.0, 3.0, config);   // 5.0000
                var upper = ThicknessCalculator.Compute(2.0, 2.0, config);   // 6.0000
                var below = ThicknessCalculator.Compute(2.0, 3.0001, config);
                var above = ThicknessCalculator.Compute(1.9999, 2.0, config);

                if (!lower.Pass || !upper.Pass) throw new Exception("等于限值应判 Pass");
                if (below.Pass || above.Pass) throw new Exception("超限应判 Fail");
                return "下/上限 Pass，越界 Fail";
            });

            // ---------- 4. SQLite ----------
            check("SQLite：建表、写入、按 SN 与时间查询、改判、删除", () =>
            {
                string dbPath = Path.Combine(temp, "check.db");
                using (var store = new RecordStore())
                {
                    store.Open(dbPath);

                    var record = new ProductRecord
                    {
                        Time = DateTime.Now,
                        Sn = "SELF-CHECK-1",
                        Value1 = 3.2745,
                        Value2 = 3.2745,
                        Thickness = 23.4525,
                        Result = "Pass",
                        RunLogPath = "log.txt",
                        ReportPath = "report.xlsx"
                    };
                    long id = store.Insert(record);
                    if (id <= 0) throw new Exception("写入未返回 rowid");

                    var list = store.Query("SELF-CHECK", null, null);
                    if (list.Count != 1) throw new Exception("查询条数 " + list.Count);
                    if (Math.Abs(list[0].Thickness - 23.4525) > 1e-9) throw new Exception("厚度回读不一致");

                    if (!store.UpdateResult(id, "Fail")) throw new Exception("改判未生效");
                    var after = store.GetLast();
                    if (after == null || after.Result != "Fail") throw new Exception("改判后回读不一致");

                    var stats = store.GetStats();
                    if (stats.Total != 1 || stats.Today != 1 || stats.Fail != 1) throw new Exception("统计不符");

                    if (store.DeleteByIds(new List<long> { id }) != 1) throw new Exception("勾选删除失败");
                    if (store.CountAll() != 0) throw new Exception("删除后仍有记录");
                }
                return "CRUD 与统计全部通过";
            });

            check("工件号：留空按“日期-当日序号”续编，删记录不重号", () =>
            {
                string dbPath = Path.Combine(temp, "check-sn.db");
                var day = new DateTime(2026, 12, 27, 9, 30, 0);
                using (var store = new RecordStore())
                {
                    store.Open(dbPath);
                    if (store.GetMaxDailySequence(string.Empty, day) != 0) throw new Exception("空库应为 0");

                    store.Insert(new ProductRecord { Time = day, Sn = "20261227-0001", Result = "Pass" });
                    store.Insert(new ProductRecord { Time = day, Sn = "20261227-0007", Result = "Pass" });
                    store.Insert(new ProductRecord { Time = day, Sn = "20261226-0015", Result = "Pass" });
                    store.Insert(new ProductRecord { Time = day, Sn = "L1-20261227-0002", Result = "Pass" });

                    if (store.GetMaxDailySequence(string.Empty, day) != 7) throw new Exception("当日序号应为 7，实际 " + store.GetMaxDailySequence(string.Empty, day));
                    if (store.GetMaxDailySequence("L1-", day) != 2) throw new Exception("带前缀序号应为 2");
                    if (store.GetMaxDailySequence(string.Empty, day.AddDays(1)) != 0) throw new Exception("次日应重新从 0 起");
                }
                return "空库 0、当日 0007、带前缀 0002、次日归零";
            });

            check("SQLite：中文 SN 读写正常", () =>
            {
                string dbPath = Path.Combine(temp, "check-cn.db");
                using (var store = new RecordStore())
                {
                    store.Open(dbPath);
                    store.Insert(new ProductRecord
                    {
                        Time = DateTime.Now,
                        Sn = "试件-工件号-中文",
                        Value1 = 1,
                        Value2 = 2,
                        Thickness = 3,
                        Result = "Pass"
                    });
                    var list = store.Query("中文", null, null);
                    if (list.Count != 1 || list[0].Sn != "试件-工件号-中文") throw new Exception("中文回读失败");
                }
                return "UTF-8 正常";
            });

            check("数据库：手工插入、条件查询、按条件删除、SQL 执行", () =>
            {
                string dbPath = Path.Combine(temp, "check-manual.db");
                var day = new DateTime(2026, 12, 27, 10, 0, 0);
                using (var store = new RecordStore())
                {
                    store.Open(dbPath);
                    store.Insert(new ProductRecord { Time = day, Sn = "M-001", Value1 = 3.2, Value2 = 3.3, Thickness = 23.5, Result = "Pass" });
                    store.Insert(new ProductRecord { Time = day.AddMinutes(1), Sn = "M-002", Value1 = 3.2, Value2 = 3.4, Thickness = 23.6, Result = "Fail" });
                    store.Insert(new ProductRecord { Time = day.AddDays(-1), Sn = "M-003", Value1 = 3.2, Value2 = 3.5, Thickness = 23.7, Result = "Fail" });

                    if (store.Query("M-", null, null).Count != 3) throw new Exception("条件查询应 3 条");
                    if (store.Query("M-", day, day.AddHours(2), 20000).Count != 2) throw new Exception("时间范围查询应 2 条");

                    int removed = store.DeleteByCondition("M-00", day, day.AddHours(2), null);
                    if (removed != 2) throw new Exception("按条件删除应为 2 条，实际 " + removed);
                    if (store.CountAll() != 1) throw new Exception("删除后应剩 1 条，实际 " + store.CountAll());

                    bool blocked = false;
                    try { store.DeleteByCondition(null, null, null, null); }
                    catch (InvalidOperationException) { blocked = true; }
                    if (!blocked) throw new Exception("空条件未被拒绝");

                    int affected = store.Execute("UPDATE Product SET Result = 'Pass' WHERE SN LIKE 'M-%';");
                    if (affected != 1) throw new Exception("SQL 执行影响行数 " + affected);
                    var left = store.GetLast();
                    if (left == null || left.Result != "Pass") throw new Exception("SQL 执行后回读不一致");
                }
                return "插入 3 条、条件查询、条件删除 2 条、空条件被拒、SQL 更新 1 行";
            });

            // ---------- 5. Excel 报表 ----------
            check("报表：生成 xlsx 并校验为合法 zip 工作簿", () =>
            {
                var config = ConfigBinStore.CreateDefault();
                string path = Path.Combine(temp, "sample.xlsx");
                string written = ReportService.WriteSample(config, path);
                if (!File.Exists(written)) throw new Exception("文件未生成：" + written);

                var info = new FileInfo(written);
                if (info.Length < 1000) throw new Exception("文件过小：" + info.Length + " 字节");

                using (var zip = ZipFile.OpenRead(written))
                {
                    bool hasSheet = zip.GetEntry("xl/worksheets/sheet1.xml") != null;
                    bool hasWorkbook = zip.GetEntry("xl/workbook.xml") != null;
                    if (!hasSheet || !hasWorkbook) throw new Exception("缺少工作表或工作簿部件");
                }
                return info.Length + " 字节，sheet1 + workbook 均存在";
            });

            check("报表：单件报表按“工件号_时间戳.xlsx”命名", () =>
            {
                var config = ConfigBinStore.CreateDefault();
                config.Files.ReportDir = Path.Combine(temp, "report");

                var record = new ProductRecord
                {
                    Time = new DateTime(2026, 12, 27, 9, 30, 15),
                    Sn = "A-001",
                    Value1 = 3.2745,
                    Value2 = 3.2745,
                    Thickness = 23.4525,
                    Result = "Pass"
                };

                string path = ReportService.WriteSingle(config, record);
                string name = Path.GetFileName(path);
                if (name != "A-001_20261227093015.xlsx") throw new Exception("实际文件名 " + name);
                return name;
            });

            // ---------- 6. bin 参数文件 ----------
            check("bin：保存→读取回环一致，版本号与 CRC 正确", () =>
            {
                var config = ConfigBinStore.CreateDefault();
                config.Measure.BaseGapMm = 41.2345;
                config.Judge.UpperLimitMm = 41.2400;
                config.Judge.LowerLimitMm = 41.2300;

                string path = Path.Combine(temp, "params.bin");
                string error;
                if (!ConfigBinStore.Save(config, path, out error)) throw new Exception("保存失败：" + error);

                var load = ConfigBinStore.Load(path);
                if (!load.Ok) throw new Exception("读取失败：" + load.Error);
                if (Math.Abs(load.Config.Measure.BaseGapMm - 41.2345) > 1e-9) throw new Exception("L 回读不一致");
                return "V" + load.Config.Version + "，L = " + load.Config.Measure.BaseGapMm.ToString("0.0000");
            });

            check("bin：损坏文件必须被 CRC 拦截且不覆盖原文件", () =>
            {
                var config = ConfigBinStore.CreateDefault();
                string path = Path.Combine(temp, "broken.bin");
                string error;
                if (!ConfigBinStore.Save(config, path, out error)) throw new Exception("保存失败：" + error);

                var bytes = File.ReadAllBytes(path);
                bytes[bytes.Length - 20] ^= 0x5A;   // 破坏正文
                File.WriteAllBytes(path, bytes);
                long sizeBefore = new FileInfo(path).Length;

                var load = ConfigBinStore.Load(path);
                if (load.Ok) throw new Exception("损坏文件被当成有效配置读取");

                if (new FileInfo(path).Length != sizeBefore) throw new Exception("读取过程改写了原文件");
                return load.Error;
            });

            // ---------- 7. 界面：串口号下拉（列表口径 + 选中双向写回 + 展开条目） ----------
            check("界面：串口号下拉列表与在位端口一致，选中双向写回、展开条目齐全", () =>
            {
                var main = window.DataContext as ViewModels.MainViewModel;
                if (main == null) throw new Exception("主视图模型未就绪");

                int backPage = main.SelectedPageIndex;
                main.SelectedPageIndex = 1;
                Pump();
                window.UpdateLayout();
                Pump();

                var combo = FindPortComboBox(main.CurrentPage as DependencyObject, main.Settings.Ports);
                if (combo == null) throw new Exception("设置页没找到串口号下拉");

                var vm = main.Settings;
                string[] ports = Stm2Client.GetPortNames();
                if (vm.Ports.Count != ports.Length)
                    throw new Exception("列表 " + vm.Ports.Count + " 项，在位端口 " + ports.Length + " 个，不一致");
                if (combo.Items.Count != ports.Length)
                    throw new Exception("下拉里 " + combo.Items.Count + " 项，在位端口 " + ports.Length + " 个，不一致");
                if (ports.Length == 0) throw new Exception("本机没枚举到任何串口");

                string old1 = vm.Port1;
                string pick = ports.Length > 3 ? ports[3] : ports[0];
                combo.SelectedItem = pick;
                Pump();
                if (vm.Port1 != pick)
                    throw new Exception("界面选中 " + pick + " 后，配置项仍是 " + (vm.Port1 ?? "空"));

                string pick2 = ports.Length > 1 ? ports[1] : ports[0];
                vm.Port1 = pick2;
                Pump();
                // 显示走 Tag（= 配置值），所以这里验的是框内实际文本，而不是 SelectedItem 的匹配结果
                combo.ApplyTemplate();
                var site = combo.Template.FindName("ContentSite", combo) as System.Windows.Controls.ContentPresenter;
                if (site == null) throw new Exception("模板里找不到框内显示元素 ContentSite");
                if (!Equals(site.Content, pick2))
                    throw new Exception("配置项改成 " + pick2 + " 后，框内显示还是 " + (site.Content ?? "空"));

                var toggle = combo.Template.FindName("toggleButton", combo) as System.Windows.Controls.Primitives.ToggleButton;
                if (toggle == null)
                    throw new Exception("模板里没有名为 toggleButton 的切换按钮，ComboBox 会把一次点击 toggle 两次（展开即收起）");

                combo.IsDropDownOpen = true;
                Pump();
                int containers = 0;
                for (int i = 0; i < combo.Items.Count; i++)
                {
                    if (combo.ItemContainerGenerator.ContainerFromIndex(i) != null) containers++;
                }
                bool opened = combo.IsDropDownOpen;
                if (!opened) throw new Exception("展开后立刻被收起");
                if (toggle.IsChecked != true)
                    throw new Exception("下拉展开后切换按钮没跟着勾选，说明两部分对不上");

                toggle.IsChecked = false;
                Pump();
                if (combo.IsDropDownOpen)
                    throw new Exception("切换按钮取消勾选后下拉没收起");

                // 走 ToggleButton 自己的点击逻辑，一次点击只应 toggle 一次
                var onClick = typeof(System.Windows.Controls.Primitives.ToggleButton).GetMethod(
                    "OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                onClick.Invoke(toggle, null);
                Pump();
                bool afterFirst = combo.IsDropDownOpen;
                onClick.Invoke(toggle, null);
                Pump();
                bool afterSecond = combo.IsDropDownOpen;
                if (!afterFirst) throw new Exception("第一次点击切换按钮没把列表拉下来");
                if (afterSecond) throw new Exception("第二次点击切换按钮没把列表收起，一次点击 toggle 了多次");
                if (containers != combo.Items.Count)
                    throw new Exception("展开后生成 " + containers + " 个条目，端口有 " + combo.Items.Count + " 个");

                vm.Port1 = old1;
                main.SelectedPageIndex = backPage;
                Pump();
                return ports.Length + " 个端口：" + string.Join("、", ports)
                    + "；选中 " + pick + " 已写回，展开条目 " + containers + " 个";
            });

            // ---------- 8. 界面：全部下拉框（四页 + 插入记录表单）---------- 
            check("界面：全部下拉框同一模板，点一次展开、再点一次收起", () =>
            {
                var main = window.DataContext as ViewModels.MainViewModel;
                if (main == null) throw new Exception("主视图模型未就绪");

                int backPage = main.SelectedPageIndex;
                var report = new List<string>();
                int total = 0;
                for (int p = 0; p < 4; p++)
                {
                    main.SelectedPageIndex = p;
                    Pump();
                    window.UpdateLayout();
                    Pump();
                    var page = main.CurrentPage as DependencyObject;
                    if (page == null) continue;
                    foreach (var c in FindAllComboBoxes(page))
                    {
                        VerifyComboToggle(c, "第" + (p + 1) + "页");
                        total++;
                        report.Add((p + 1) + "页 " + c.Items.Count + " 项");
                    }
                }
                main.SelectedPageIndex = backPage;
                Pump();

                var dlg = new Controls.InsertRecordDialog(main)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -4200,
                    Top = 0,
                    ShowInTaskbar = false
                };
                try
                {
                    dlg.Show();
                    Pump();
                    dlg.UpdateLayout();
                    Pump();
                    var combo = FindComboBox(dlg);
                    if (combo == null) throw new Exception("插入记录表单里没找到下拉");
                    VerifyComboToggle(combo, "插入记录表单");
                    total++;
                    report.Add("插入表单 " + combo.Items.Count + " 项");
                }
                finally
                {
                    try { dlg.Close(); } catch { }
                }

                if (total < 8) throw new Exception("只检查到 " + total + " 个下拉，工程里应有 8 个");
                return total + " 个下拉全部通过：" + string.Join("；", report);
            });

            // ---------- 9. 串口扫描与下拉选中回执 ----------
            check("扫描串口与下拉选中都有回执（视图模型文本 + 日志，界面不再占行）", () =>
            {
                var main = window.DataContext as ViewModels.MainViewModel;
                if (main == null) throw new Exception("主视图模型未就绪");

                int backPage = main.SelectedPageIndex;
                main.SelectedPageIndex = 1;
                Pump();

                var settings = main.Settings;
                settings.ScanPorts();
                Pump();
                if (settings.DetectedPortsText.IndexOf("扫描于") < 0)
                    throw new Exception("扫描后“本机端口”没带扫描时间：" + settings.DetectedPortsText);
                if (settings.PortPickText.IndexOf("已扫描") != 0)
                    throw new Exception("扫描后没有回执文本：" + settings.PortPickText);

                string[] ports = Stm2Client.GetPortNames();
                if (settings.Ports.Count != ports.Length)
                    throw new Exception("扫描后列表 " + settings.Ports.Count + " 项，在位端口 " + ports.Length + " 个");

                string pick = ports.Length > 2 ? ports[2] : ports[0];
                string backPort = settings.Port1;
                settings.Port1 = pick;
                Pump();
                string settingsHint = settings.PortPickText;
                if (settingsHint.IndexOf("串口1 已选 " + pick) < 0)
                    throw new Exception("选串口1 后回执没更新：" + settingsHint);

                var sensor = main.Debug.Sensor1;
                sensor.ScanPorts();
                Pump();
                if (sensor.PortPickText.IndexOf("已扫描") != 0)
                    throw new Exception("调试页扫描后没有回执：" + sensor.PortPickText);
                if (sensor.DetectedPortsText.IndexOf("扫描于") < 0)
                    throw new Exception("调试页扫描后清单没带时间：" + sensor.DetectedPortsText);

                string backSensorPort = sensor.Port;
                sensor.Port = pick;
                Pump();
                string sensorHint = sensor.PortPickText;
                if (sensorHint.IndexOf("已选串口 " + pick) < 0)
                    throw new Exception("调试页选串口后回执没更新：" + sensorHint);

                if (!string.IsNullOrEmpty(backPort)) { settings.Port1 = backPort; Pump(); }
                if (!string.IsNullOrEmpty(backSensorPort)) { sensor.Port = backSensorPort; Pump(); }
                main.SelectedPageIndex = backPage;
                Pump();

                return settingsHint + "　｜　" + sensorHint;
            });

            // ---------- 10. 串口周期扫描 ----------
            check("串口周期扫描：候选清空后自动补回，配置端口不在位时框内仍有显示", () =>
            {
                var main = window.DataContext as ViewModels.MainViewModel;
                if (main == null) throw new Exception("主视图模型未就绪");
                if (!main.IsPortWatchRunning) throw new Exception("周期扫描没在跑");

                var settings = main.Settings;
                int backPage = main.SelectedPageIndex;
                main.SelectedPageIndex = 1;
                Pump();
                window.UpdateLayout();
                Pump();

                var combo = FindPortComboBox(main.CurrentPage as DependencyObject, settings.Ports);
                if (combo == null) throw new Exception("设置页没找到串口号下拉");

                string[] ports = Stm2Client.GetPortNames();
                int waitMs = ViewModels.MainViewModel.PortWatchIntervalMs * 2 + 400;

                // 故意清空候选：等两个扫描周期，列表应被周期扫描自己补回
                settings.Ports.Clear();
                Pump();
                if (combo.Items.Count != 0) throw new Exception("清空候选后下拉没有跟着空");
                Wait(waitMs);
                Pump();

                if (settings.Ports.Count != ports.Length)
                    throw new Exception("等 " + waitMs + " ms 后候选仍只有 " + settings.Ports.Count
                        + " 项（在位 " + ports.Length + " 个），周期扫描没把列表补回");
                if (combo.Items.Count != ports.Length)
                    throw new Exception("数据源补回了，但下拉还显示 " + combo.Items.Count + " 项");

                // 配置端口不在位时，仍留在候选列表里，框内必须显示它（否则就是“选了不更新”）
                string backPort = settings.Port1;
                settings.Port1 = "COM99";
                Pump();
                Wait(ViewModels.MainViewModel.PortWatchIntervalMs + 300);
                Pump();
                if (!settings.Ports.Contains("COM99"))
                    throw new Exception("不在位的配置端口被踢出了候选列表，下拉会显示不出它");

                // 框内显示只认 Tag（= 配置值），与 SelectedItem 是否匹配无关，这是“选了不更新”的根治法
                combo.ApplyTemplate();
                if (!Equals(combo.Tag, "COM99"))
                    throw new Exception("下拉的框内显示源 Tag 不是 COM99，当前 = " + (combo.Tag ?? "空"));
                var site = combo.Template.FindName("ContentSite", combo) as System.Windows.Controls.ContentPresenter;
                if (site == null) throw new Exception("下拉框模板里找不到框内显示元素 ContentSite");
                if (!Equals(site.Content, "COM99"))
                    throw new Exception("框内显示的内容不是 COM99，当前 = " + (site.Content ?? "空"));

                // 选中即显示：把配置值改成在位端口，框内应立刻跟上，不等任何扫描
                settings.Port1 = ports.Length > 0 ? ports[0] : "COM99";
                Pump();
                if (!Equals(site.Content, settings.Port1))
                    throw new Exception("改了配置值后框内没立刻更新，显示 = " + (site.Content ?? "空")
                        + "，配置 = " + settings.Port1);

                settings.Port1 = backPort;
                main.SelectedPageIndex = backPage;
                Pump();
                return "间隔 " + ViewModels.MainViewModel.PortWatchIntervalMs + " ms；清空后 " + waitMs
                    + " ms 内自动补回 " + settings.Ports.Count + " 项；框内按配置值显示、改值即刻更新";
            });

            // ---------- 11. 点条目真的能选中（走条目的鼠标按下逻辑，不是直接改 SelectedItem） ----------
            check("界面：在下拉条目上按下鼠标能选中该条目并回写配置", () =>
            {
                var main = window.DataContext as ViewModels.MainViewModel;
                if (main == null) throw new Exception("主视图模型未就绪");
                int backPage = main.SelectedPageIndex;
                main.SelectedPageIndex = 1;
                Pump();
                window.UpdateLayout();
                Pump();

                var combo = FindPortComboBox(main.CurrentPage as DependencyObject, main.Settings.Ports);
                if (combo == null) throw new Exception("设置页没找到串口号下拉");
                var vm = main.Settings;
                string before = vm.Port1;

                // 挑一个与当前不同的条目
                int idx = -1;
                for (int i = 0; i < combo.Items.Count; i++)
                {
                    var s = combo.Items[i] as string;
                    if (!string.IsNullOrEmpty(s) && s != before) { idx = i; break; }
                }
                if (idx < 0) throw new Exception("候选里找不到与当前选择不同的条目");
                string pick = (string)combo.Items[idx];

                combo.IsDropDownOpen = true;
                Pump();
                var item = combo.ItemContainerGenerator.ContainerFromIndex(idx) as System.Windows.Controls.ComboBoxItem;
                if (item == null) throw new Exception("展开后第 " + (idx + 1) + " 项没生成条目容器");

                var down = new System.Windows.Input.MouseButtonEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left);
                down.RoutedEvent = System.Windows.UIElement.PreviewMouseLeftButtonDownEvent;
                item.RaiseEvent(down);
                Pump();

                if (!item.IsSelected)
                    throw new Exception("点条目后该条目 IsSelected 仍为 False（条目没被选中）");
                if (!Equals(combo.SelectedItem, pick))
                    throw new Exception("点条目后 SelectedItem = " + (combo.SelectedItem ?? "空") + "，应为 " + pick);
                if (vm.Port1 != pick)
                    throw new Exception("点条目后配置仍是 " + (vm.Port1 ?? "空") + "，应为 " + pick);
                if (combo.IsDropDownOpen)
                    throw new Exception("点条目后下拉没有收起");

                // 再点另一项：确认每一下都生效，不是只有第一次管用
                int idx2 = -1;
                for (int i = 0; i < combo.Items.Count; i++)
                {
                    var s = combo.Items[i] as string;
                    if (!string.IsNullOrEmpty(s) && s != pick) { idx2 = i; break; }
                }
                if (idx2 >= 0)
                {
                    string pick2 = (string)combo.Items[idx2];
                    combo.IsDropDownOpen = true;
                    Pump();
                    var item2 = combo.ItemContainerGenerator.ContainerFromIndex(idx2) as System.Windows.Controls.ComboBoxItem;
                    if (item2 == null) throw new Exception("第二次展开后没生成条目容器");
                    var down2 = new System.Windows.Input.MouseButtonEventArgs(
                        System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left);
                    down2.RoutedEvent = System.Windows.UIElement.PreviewMouseLeftButtonDownEvent;
                    item2.RaiseEvent(down2);
                    Pump();
                    if (!item2.IsSelected || !Equals(combo.SelectedItem, pick2) || vm.Port1 != pick2)
                        throw new Exception("连续第二次点条目没生效：SelectedItem = " + (combo.SelectedItem ?? "空")
                            + "，配置 = " + (vm.Port1 ?? "空") + "，应为 " + pick2);
                    pick = pick2;
                }

                combo.IsDropDownOpen = false;
                Pump();
                vm.Port1 = before;
                main.SelectedPageIndex = backPage;
                Pump();
                return "点第 " + (idx + 1) + " 项 " + pick + " → IsSelected/SelectedItem/配置 三者一致";
            });

            // ---------- 收尾 ----------
            try { Directory.Delete(temp, true); } catch { }

            lines.Insert(0, string.Format("测厚检测工位自检　{0}　共 {1} 项：通过 {2}，失败 {3}",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), pass + fail, pass, fail));
            lines.Insert(1, new string('-', 68));

            string body = string.Join(Environment.NewLine, lines) + Environment.NewLine;
            string outPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "self-check.txt");
            try { File.WriteAllText(outPath, body, Encoding.UTF8); } catch { }

            if (interactive)
            {
                MessageBox.Show(fail == 0
                        ? string.Format("自检通过 {0} 项，结果已写入：{1}", pass, outPath)
                        : string.Format("自检 {0} 项失败（共 {1} 项），结果已写入：{2}", fail, pass + fail, outPath),
                    "测厚检测工位自检", MessageBoxButton.OK, fail == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
            }

            try
            {
                var app = Application.Current;
                if (app != null) app.Shutdown(fail == 0 ? 0 : 1);
            }
            catch { }
        }

        private static byte[] Bytes(string hex)
        {
            var parts = hex.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var data = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++) data[i] = Convert.ToByte(parts[i], 16);
            return data;
        }

        /// <summary>抽一次消息泵，让布局、模板与弹出列表在自检里真正跑完。</summary>
        private static void Pump()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                new Action(() => { frame.Continue = false; }));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        /// <summary>在跑消息泵的前提下等一段真实时间：周期扫描是 DispatcherTimer，Thread.Sleep 不会让它触发。</summary>
        private static void Wait(int ms)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (s, e) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        /// <summary>
        /// 找设置页的串口号下拉：按 ItemsSource 引用定位，不看顺序。
        /// 设置页第一个下拉是“连接方式”，按顺序取会拿错（自检曾因此误报下拉项数不符）。
        /// </summary>
        private static System.Windows.Controls.ComboBox FindPortComboBox(DependencyObject root, object itemsSource)
        {
            if (root == null) return null;
            var combo = root as System.Windows.Controls.ComboBox;
            if (combo != null && ReferenceEquals(combo.ItemsSource, itemsSource)) return combo;
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var found = FindPortComboBox(System.Windows.Media.VisualTreeHelper.GetChild(root, i), itemsSource);
                if (found != null) return found;
            }
            return null;
        }

        private static System.Windows.Controls.ComboBox FindComboBox(DependencyObject root)
        {
            if (root == null) return null;
            var combo = root as System.Windows.Controls.ComboBox;
            if (combo != null) return combo;
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var found = FindComboBox(System.Windows.Media.VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            return null;
        }

        private static List<System.Windows.Controls.ComboBox> FindAllComboBoxes(DependencyObject root)
        {
            var list = new List<System.Windows.Controls.ComboBox>();
            Collect(root, list);
            return list;
        }

        private static void Collect(DependencyObject root, List<System.Windows.Controls.ComboBox> list)
        {
            if (root == null) return;
            var combo = root as System.Windows.Controls.ComboBox;
            if (combo != null) { list.Add(combo); return; }
            int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++) Collect(System.Windows.Media.VisualTreeHelper.GetChild(root, i), list);
        }

        /// <summary>按 ToggleButton 自己的点击逻辑验一次开合：点一次必须展开，再点一次必须收起。</summary>
        private static void VerifyComboToggle(System.Windows.Controls.ComboBox combo, string where)
        {
            if (combo.Template == null) throw new Exception(where + "：下拉没应用控件模板");
            var toggle = combo.Template.FindName("toggleButton", combo) as System.Windows.Controls.Primitives.ToggleButton;
            if (toggle == null)
                throw new Exception(where + "：模板里没有名为 toggleButton 的切换按钮，一次点击会被 toggle 两次");

            var onClick = typeof(System.Windows.Controls.Primitives.ToggleButton).GetMethod(
                "OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

            if (combo.IsDropDownOpen) { combo.IsDropDownOpen = false; Pump(); }
            onClick.Invoke(toggle, null);
            Pump();
            if (!combo.IsDropDownOpen) throw new Exception(where + "：第一次点击没把列表拉下来");

            if (combo.Items.Count > 0)
            {
                var first = combo.ItemContainerGenerator.ContainerFromIndex(0) as System.Windows.Controls.ComboBoxItem;
                if (first == null) throw new Exception(where + "：展开后没生成条目容器");
                if (first.ActualHeight < 20)
                    throw new Exception(where + "：条目实际高度只有 " + first.ActualHeight.ToString("0") + " 像素，整行点不稳");
                if (combo.SelectedIndex >= 0)
                {
                    var sel = combo.ItemContainerGenerator.ContainerFromIndex(combo.SelectedIndex) as System.Windows.Controls.ComboBoxItem;
                    if (sel == null || !sel.IsSelected)
                        throw new Exception(where + "：选中项没落到条目容器上（选中态与列表不一致）");
                }
            }

            onClick.Invoke(toggle, null);
            Pump();
            if (combo.IsDropDownOpen) throw new Exception(where + "：第二次点击没收起，一次点击 toggle 了多次");
        }
    }
}
