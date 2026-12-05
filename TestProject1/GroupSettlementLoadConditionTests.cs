using Microsoft.VisualStudio.TestTools.UnitTesting;
using PileDesign.Models.InputData;
using PileDesign.Services;
using PileDesign.ViewModels;
using System.Linq;
using System.Text.RegularExpressions;

namespace TestProject1
{
    /// <summary>
    /// 群杭沈下の荷重条件 (1 組) と、個別矩形の荷重の決め方。
    ///
    /// <para>個別矩形の荷重 QA は既定で杭の軸力から決める。以前は手で入れた値も解析のたびに軸力で上書きしており、
    /// 与えた荷重とプログラムが決めた値の区別がつかなかった。手で入れた矩形は上書きせず、
    /// 「荷重を軸力から作り直す」で軸力に戻す。</para>
    ///
    /// <para>画面は「荷重条件」(荷重面・荷重タイプ・矩形荷重) と「解析」(基礎梁なし / あり) に分ける。
    /// 以前は「解析（一般）」「解析（反復）」の 2 つのタブにそれぞれ荷重面と矩形荷重の表があり、
    /// どちらを変えるとどの解析に効くのかが分からなかった。</para>
    /// </summary>
    [TestClass]
    public class GroupSettlementLoadConditionTests
    {
        [TestMethod]
        public void ManuallyEnteredLoads_AreNotOverwrittenByTheAxialForce()
        {
            var (model, _) = IterativeBeamSettlementInvariantTests.Scene();
            if (model == null) return;
            var pgs = model.PileGroupSettlement;
            // 計算例5 は荷重面等価径を入れていないので、杭ごとの矩形を作れるように入れる
            foreach (var sp in model.ElementDivision.SoilPiles) sp.GroupPileLoadDia = 1.0;
            pgs.LoadingType = "個別矩形";
            var linked = pgs.RectLoads.Where(r => r.LinkedPileNo > 0).ToList();
            Assert.IsTrue(linked.Count >= 2, "前提: 杭に紐付く矩形が 2 つ以上ある");

            var manual = linked[0];
            var auto = linked[1];
            manual.QAInput = 1234;                 // 表で入れた (手入力)
            auto.QA = 9999;                        // プログラムが入れた値 (手入力ではない)
            Assert.IsTrue(manual.IsQaManual && manual.QASource == "手入力");
            Assert.IsFalse(auto.IsQaManual);
            Assert.AreEqual("軸力", auto.QASource);

            var result = new SettlementAnalysisService().PerformSettlementAnalysis(
                pgs, model.PileLayoutItems, model.ElementDivision.SoilPiles, model.GridXItems, model.GridYItems,
                -10, 40, -10, 40, 0, 0, 5, 5);
            Assert.IsTrue(result.Success, result.ErrorMessage);

            var after = pgs.RectLoads.ToDictionary(r => r.LinkedPileNo);
            var autoPile = model.PileLayoutItems.First(p => p.PileNo == auto.LinkedPileNo);
            Assert.AreEqual(1234, after[manual.LinkedPileNo].QA, 1e-9, "手で入れた荷重を解析が軸力で上書きしました");
            Assert.AreEqual(autoPile.AxialForceVL0 + autoPile.AxialForceVLAdditional, after[auto.LinkedPileNo].QA, 1e-9,
                "手入力でない荷重が軸力から決まっていません");

            // 「荷重を軸力から作り直す」で手入力も軸力に戻る
            var vm = new MainWindowViewModel { CurrentInputModel = model };
            vm.RebuildRectLoadsFromAxialForceCommand.Execute(null);
            var manualPile = model.PileLayoutItems.First(p => p.PileNo == manual.LinkedPileNo);
            var rebuilt = pgs.RectLoads.First(r => r.LinkedPileNo == manual.LinkedPileNo);
            Assert.AreEqual(manualPile.AxialForceVL0 + manualPile.AxialForceVLAdditional, rebuilt.QA, 1e-9);
            Assert.IsFalse(rebuilt.IsQaManual, "作り直したのに手入力の印が残っています");
        }

        /// <summary>手入力の印は保存・複製で失われない (失うと、開き直した後の解析で手入力が軸力に戻る)。</summary>
        [TestMethod]
        public void TheManualMark_SurvivesCloneAndSave()
        {
            var r = new RectLoad { X1 = 0, X2 = 1, Y1 = 0, Y2 = 1, LinkedPileNo = 3 };
            r.QAInput = 500;
            Assert.IsTrue(r.Clone().IsQaManual, "複製で手入力の印が落ちます");
            string json = System.Text.Json.JsonSerializer.Serialize(r);
            StringAssert.Contains(json, "\"IsQaManual\":true", "保存に手入力の印が入っていません");
            Assert.IsFalse(json.Contains("QAInput") || json.Contains("QASource"), "画面用の値まで保存しています");
        }

        /// <summary>荷重条件・解析のタブを実際に描く (タブの中身は選んだときに組まれるので、開くだけの試験では参照の誤りを踏まない)。</summary>
        [TestMethod]
        public void TheLoadConditionAndAnalysisTabs_Render()
        {
            var (model, _) = IterativeBeamSettlementInvariantTests.Scene();
            if (model == null) return;
            int rendered = 0;
            var captured = XamlSmokeTestSupport.RunOnStaThread(() =>
            {
                XamlSmokeTestSupport.EnsureApplicationResources();
                var vm = new MainWindowViewModel { CurrentInputModel = model };
                var window = new PileDesign.Views.GroupSettlementWindow
                {
                    DataContext = vm, ShowActivated = false,
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -20000, Top = -20000,
                };
                window.Show();
                try
                {
                    foreach (var tab in new[] { window.TabItemLoadNonBeam, window.TabItemLoadBeamAware })
                    {
                        window.GroupPileTabControl.SelectedItem = tab;
                        window.UpdateLayout();
                        rendered++;
                    }
                    vm.IsGroupSettlementWithBeamSelected = true;   // 基礎梁ありの中身も描く
                    window.UpdateLayout();
                    window.SelectTab(MainWindowViewModel.GroupSettlementInputTab.Analysis);
                    Assert.AreSame(window.TabItemLoadBeamAware, window.GroupPileTabControl.SelectedItem);
                    window.BeamLoadSourceComboBox.SelectedItem = GroupSettlementWithBeamCalculationViewModel.SourceAxialForce;
                    Assert.AreEqual(GroupSettlementWithBeamCalculationViewModel.SourceAxialForce, vm.GroupSettlementBeamLoadSource);
                    model.PileGroupSettlement.RectLoads.Clear();
                    window.UpdateLayout();
                    Assert.AreNotEqual("矩形荷重: 未設定", window.BeamRectLoadStatus.Text, "杭軸力を選んでいるのに矩形荷重を必須と表示しています");
                    window.BeamLoadSourceComboBox.SelectedItem = GroupSettlementWithBeamCalculationViewModel.SourceRectLoads;
                    window.UpdateLayout();
                    Assert.AreEqual("矩形荷重: 未設定", window.BeamRectLoadStatus.Text);

                    // 杭頭ばねに単杭沈下の荷重-沈下曲線を使うので、単杭沈下解析が済んでいるかを準備に出す
                    vm.IsVerticalAnalysisDone = false;
                    window.UpdateLayout();
                    StringAssert.StartsWith(window.BeamSinglePileStatus.Text, "単杭沈下解析: 未実行", "単杭沈下解析をしていないことを準備に出していません");
                    vm.IsVerticalAnalysisDone = true;
                    window.UpdateLayout();
                    Assert.AreEqual("単杭沈下解析: 実行済み", window.BeamSinglePileStatus.Text);

                    // 画面の下に「取り消しは Ctrl+Z、ファイルへの保存は Ctrl+S」と書くので、この画面でも効くこと
                    // (モードレスなのでメイン画面の割り当ては届かない)
                    const System.Windows.Input.ModifierKeys ctrl = System.Windows.Input.ModifierKeys.Control;
                    const System.Windows.Input.ModifierKeys ctrlShift = ctrl | System.Windows.Input.ModifierKeys.Shift;
                    foreach (var (key, mods, command, what) in new (System.Windows.Input.Key, System.Windows.Input.ModifierKeys, System.Windows.Input.ICommand, string)[]
                    {
                        (System.Windows.Input.Key.Z, ctrl, vm.UndoCommand, "元に戻す"),
                        (System.Windows.Input.Key.Y, ctrl, vm.RedoCommand, "やり直し"),
                        (System.Windows.Input.Key.S, ctrl, vm.SaveInputModelFileCommand, "上書き保存"),
                        (System.Windows.Input.Key.S, ctrlShift, vm.SaveInputModelFileAsCommand, "名前を付けて保存"),
                    })
                    {
                        var binding = window.InputBindings.OfType<System.Windows.Input.KeyBinding>()
                            .FirstOrDefault(b => b.Key == key && b.Modifiers == mods);
                        Assert.IsNotNull(binding, $"{mods}+{key} を割り当てていません");
                        Assert.AreSame(command, binding.Command, $"{mods}+{key} が{what}の命令につながっていません");
                    }
                    StringAssert.Contains(window.FooterNote.Text, "Ctrl+S", "画面の下に保存のキーを書いていません");
                }
                finally { window.Close(); }
            }, out bool timedOut);
            if (timedOut) { Assert.Inconclusive("60 秒以内に終わらなかったためスキップ"); return; }
            if (captured != null) Assert.Fail($"{captured.GetType().Name}: {captured.Message}\n{captured.StackTrace}");
            Assert.AreEqual(2, rendered);
        }

        /// <summary>
        /// 群杭沈下の画面で Ctrl+S / Ctrl+Shift+S を押すと保存の命令が走り、その前に<b>打ちかけの値を確定する</b>こと。
        /// 値をモデルへ書くのはセルを出たとき・欄からフォーカスが外れたときなので、確定せずに保存すると、
        /// 画面に出ている値がファイルに入らない (この画面は保存ボタンが無く、キーで保存する)。
        /// </summary>
        [TestMethod]
        public void SaveKeys_CommitWhatIsBeingTypedBeforeSaving()
        {
            var (model, _) = IterativeBeamSettlementInvariantTests.Scene();
            if (model == null) return;
            var pgs = model.PileGroupSettlement;
            var layer = pgs.SettlementSoilLayers.FirstOrDefault();
            Assert.IsNotNull(layer, "前提: 沈下用の土層がある");
            double typedEk = System.Math.Round(layer!.Ek) + 1234;
            double typedTop = System.Math.Round(pgs.SoilLayersTopAltitude, 2) + 0.25;
            var seen = new System.Collections.Generic.List<(string what, double ek, double top)>();
            var captured = XamlSmokeTestSupport.RunOnStaThread(() =>
            {
                XamlSmokeTestSupport.EnsureApplicationResources();
                var vm = new MainWindowViewModel { CurrentInputModel = model };
                var window = new PileDesign.Views.GroupSettlementWindow
                {
                    DataContext = vm, ShowActivated = false,
                    WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -20000, Top = -20000,
                };
                window.Show();
                try
                {
                    window.GroupPileTabControl.SelectedItem = window.TabItemSettlementSoilLayers;
                    window.UpdateLayout();

                    // 実機ではファイルへ保存する。ここでは書かず、命令が走った時点のモデルの値を控える
                    const System.Windows.Input.ModifierKeys ctrl = System.Windows.Input.ModifierKeys.Control;
                    const System.Windows.Input.ModifierKeys ctrlShift = ctrl | System.Windows.Input.ModifierKeys.Shift;
                    foreach (var (mods, what) in new[] { (ctrl, "上書き保存"), (ctrlShift, "名前を付けて保存") })
                    {
                        var binding = window.InputBindings.OfType<System.Windows.Input.KeyBinding>()
                            .Single(b => b.Key == System.Windows.Input.Key.S && b.Modifiers == mods);
                        binding.Command = new Probe(() => seen.Add((what, layer.Ek, pgs.SoilLayersTopAltitude)));
                    }

                    // 表のセルで打ちかけ → Ctrl+S
                    var grid = window.DataGridSettlementSoilLayers;
                    var column = grid.Columns.OfType<System.Windows.Controls.DataGridTextColumn>()
                        .First(c => (c.Binding as System.Windows.Data.Binding)?.Path.Path == nameof(SettlementSoilLayer.Ek));
                    grid.CurrentCell = new System.Windows.Controls.DataGridCellInfo(layer, column);
                    Assert.IsTrue(grid.BeginEdit(), "前提: Ek のセルは編集できる");
                    var cellBox = column.GetCellContent(layer) as System.Windows.Controls.TextBox;
                    Assert.IsNotNull(cellBox, "前提: 編集中のセルは入力欄");
                    cellBox!.Text = typedEk.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    Assert.AreNotEqual(typedEk, layer.Ek, "前提: 打ちかけの値はまだモデルに入っていない");
                    Assert.IsTrue(window.TryRouteSaveKey(System.Windows.Input.Key.S, ctrl, cellBox));

                    // 表の外の欄 (土層上端 Z) で打ちかけ → Ctrl+Shift+S
                    var topBox = Descendants<System.Windows.Controls.TextBox>(window).Single(t =>
                        t.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.ParentBinding.Path.Path
                            == "CurrentInputModel.PileGroupSettlement.SoilLayersTopAltitude");
                    topBox.Text = typedTop.ToString("+0.00;-0.00", System.Globalization.CultureInfo.InvariantCulture);
                    Assert.AreNotEqual(typedTop, pgs.SoilLayersTopAltitude, 1e-9, "前提: 打ちかけの値はまだモデルに入っていない");
                    Assert.IsTrue(window.TryRouteSaveKey(System.Windows.Input.Key.S, ctrlShift, topBox));

                    Assert.IsFalse(window.TryRouteSaveKey(System.Windows.Input.Key.S, System.Windows.Input.ModifierKeys.None, null),
                        "S だけで保存の命令を走らせています");
                    Assert.IsFalse(window.TryRouteSaveKey(System.Windows.Input.Key.S, System.Windows.Input.ModifierKeys.Alt | ctrl, null),
                        "Ctrl+Alt+S で保存の命令を走らせています");
                }
                finally { window.Close(); }
            }, out bool timedOut);
            if (timedOut) { Assert.Inconclusive("60 秒以内に終わらなかったためスキップ"); return; }
            if (captured != null) Assert.Fail($"{captured.GetType().Name}: {captured.Message}\n{captured.StackTrace}");

            Assert.AreEqual(2, seen.Count, "保存の命令が走った回数が違います");
            Assert.AreEqual("上書き保存", seen[0].what);
            Assert.AreEqual(typedEk, seen[0].ek, 1e-9, "Ctrl+S で、表で打ちかけの値を確定せずに保存しました");
            Assert.AreEqual("名前を付けて保存", seen[1].what);
            Assert.AreEqual(typedTop, seen[1].top, 1e-9, "Ctrl+Shift+S で、欄に打ちかけの値を確定せずに保存しました");
        }

        private sealed class Probe(System.Action run) : System.Windows.Input.ICommand
        {
            public event System.EventHandler? CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object? parameter) => true;
            public void Execute(object? parameter) => run();
        }

        private static System.Collections.Generic.IEnumerable<T> Descendants<T>(System.Windows.DependencyObject root)
            where T : System.Windows.DependencyObject
        {
            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var nested in Descendants<T>(child)) yield return nested;
            }
        }

        /// <summary>
        /// 基礎梁ありの荷重の出所は保存しない画面の選択なので、プロジェクトを取り替えたら (新規作成・ファイルを開く) 既定へ戻すこと。
        /// 以前は前のプロジェクトの選択が残り、別のファイルを開いても「杭の軸力」のまま解析画面が開いた。
        /// 元に戻す (Undo) は入力の実体を差し替えるが同じプロジェクトなので、選択を保つ。
        /// </summary>
        [TestMethod]
        public void TheBeamLoadSource_ResetsWhenTheProjectIsReplaced_ButNotOnUndo()
        {
            const string axial = GroupSettlementWithBeamCalculationViewModel.SourceAxialForce;
            const string rect = GroupSettlementWithBeamCalculationViewModel.SourceRectLoads;
            var captured = XamlSmokeTestSupport.RunOnStaThread(() =>
            {
                using var vm = new MainWindowViewModel();
                Assert.AreEqual(rect, vm.GroupSettlementBeamLoadSource, "(前提) 既定は荷重条件の矩形荷重");

                // 元に戻すでは戻らない (Undo は CurrentInputModel を差し替える)
                vm.GroupSettlementBeamLoadSource = axial;
                vm.SaveUndoState("起点");
                vm.CurrentInputModel!.PileGroupSettlement.LoadingPlaneAltitude -= 1.0;
                vm.SaveUndoState(MainWindowViewModel.AnalysisInputScope.Settlement, "荷重面");
                var beforeUndo = vm.CurrentInputModel;
                vm.UndoCommand.Execute(null);
                Assert.AreNotSame(beforeUndo, vm.CurrentInputModel, "(前提) 元に戻すが入力を差し替えていません");
                Assert.AreEqual(axial, vm.GroupSettlementBeamLoadSource, "元に戻すで荷重の出所まで既定に戻りました");

                // 新規作成で戻る。上の編集で未保存になっているので、確認を出さずに進ませるため保存済みの扱いにしてから選び直す
                vm.MarkProjectReplaced();
                vm.GroupSettlementBeamLoadSource = axial;
                vm.NewInputModelFile().GetAwaiter().GetResult();
                Assert.AreEqual(rect, vm.GroupSettlementBeamLoadSource, "新規作成のあとも前のプロジェクトの荷重の出所が残っています");

                // 別のファイルを開いても戻る
                using var other = new MainWindowViewModel();
                var files = (FileOperationService)typeof(MainWindowViewModel)
                    .GetField("_fileOperationService", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .GetValue(other)!;
                var prepared = files.PrepareSave(other.CurrentInputModel, null);
                Assert.IsNull(prepared.Error, prepared.Error?.ToString());
                string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"BeamLoadSource_{System.Guid.NewGuid():N}.pdjson");
                System.IO.File.WriteAllBytes(path, prepared.Payload!.ToArray());
                try
                {
                    var data = files.LoadProjectData(path);
                    vm.GroupSettlementBeamLoadSource = axial;
                    vm.ApplyLoadedProjectData(data, null, "読込が完了しました。");   // パスを渡すと最近使ったファイルに載る
                }
                finally { System.IO.File.Delete(path); }
                Assert.AreEqual(rect, vm.GroupSettlementBeamLoadSource, "別のファイルを開いても前のプロジェクトの荷重の出所が残っています");
            }, out bool timedOut, timeoutSeconds: 120);
            if (timedOut) { Assert.Inconclusive("120 秒以内に終わらなかったためスキップ"); return; }
            if (captured is AssertInconclusiveException) throw captured;
            if (captured != null) Assert.Fail($"{captured.GetType().Name}: {captured.Message}\n{captured.StackTrace}");
        }

        /// <summary>
        /// 基礎梁なしの解析は、荷重タイプが「個別矩形（基礎梁考慮）」でも基礎梁ありの画面を開かず、基礎梁なしの結果として記録する。
        /// 以前はこの荷重タイプだと基礎梁ありの画面を開き、そこでキャンセルしても続けて基礎梁なしの計算へ進んでいた。
        /// </summary>
        [TestMethod]
        public void TheNonBeamAnalysis_DoesNotOpenTheBeamWindow_EvenForTheBeamAwareLoadingType()
        {
            string src = TestSource.Read("Graphics_r1", "ViewModels", "MainWindowViewModel.ModelEditing.cs");
            int start = src.IndexOf("private void PileGroupSettlementAnalysis()");
            Assert.IsTrue(start > 0, "前提: 基礎梁なしの解析の入口が見つかりません");
            int end = src.IndexOf("\n        private ", start + 10);
            Assert.IsFalse(src[start..end].Contains("OpenGroupSettlementWithBeamWindow"),
                "基礎梁なしの解析から基礎梁ありの画面を開いています");

            var (model, _) = IterativeBeamSettlementInvariantTests.Scene();
            if (model == null) return;
            foreach (var sp in model.ElementDivision.SoilPiles) sp.GroupPileLoadDia = 1.0;
            var pgs = model.PileGroupSettlement;
            pgs.LoadingType = "個別矩形（基礎梁考慮）";
            pgs.CaseRecords = [];

            bool unattended = MessageService.IsUnattended;
            MessageService.IsUnattended = true;
            try
            {
                var vm = new MainWindowViewModel { CurrentInputModel = model };
                Assert.IsTrue(vm.PileGroupSettlementAnalysisCommand.CanExecute(null), vm.GroupSettlementAnalysisDisabledReason);
                vm.PileGroupSettlementAnalysisCommand.Execute(null);
            }
            finally { MessageService.IsUnattended = unattended; }

            var rec = pgs.CaseRecords.SingleOrDefault();
            Assert.IsNotNull(rec, "基礎梁なしの結果が記録されていません");
            Assert.IsFalse(rec.IsBeamAware);
            Assert.AreEqual("個別矩形", rec.LoadingType,
                "基礎梁なしの結果を「個別矩形（基礎梁考慮）」として記録すると、基礎梁ありの結果と取り違えます");
        }

        private static GroupSettlementWithBeamCalculationViewModel BeamVm(InputModel model)
            => new(new MainWindowViewModel { CurrentInputModel = model });

        /// <summary>
        /// 基礎梁ありの解析は、杭に対応しない矩形 (任意矩形・建物全体の矩形) や矩形のない杭があれば解かずに止める。
        /// 以前は対応しない矩形を黙って捨て、1 つも対応しなければ荷重 0 のまま解いていた。
        /// </summary>
        [TestMethod]
        public void TheBeamAnalysis_StopsWhenRectLoadsDoNotMatchThePiles()
        {
            var (model, _) = IterativeBeamSettlementInvariantTests.Scene();
            if (model == null) return;
            foreach (var sp in model.ElementDivision.SoilPiles) sp.GroupPileLoadDia = 1.0;
            var pgs = model.PileGroupSettlement;
            pgs.LoadingType = "個別矩形";
            var vm = BeamVm(model);
            Assert.AreEqual(GroupSettlementWithBeamCalculationViewModel.SourceRectLoads, vm.LoadSource, "既定は荷重条件の矩形荷重");
            Assert.IsNull(vm.ValidateInput(), "前提: 杭ごとの矩形なら解ける");

            // 杭に対応しない矩形 (任意矩形で足したもの)
            var extra = new RectLoad { X1 = 0, X2 = 1, Y1 = 0, Y2 = 1, QA = 500 };
            pgs.RectLoads.Add(extra);
            string? error = vm.ValidateInput();
            Assert.IsNotNull(error, "杭に対応しない矩形の荷重を黙って捨てて解こうとしています");
            StringAssert.Contains(error, "杭に対応しない矩形が 1 件");
            StringAssert.Contains(error, "500.0 kN");
            StringAssert.Contains(error, "杭ごとの矩形を作り直す");
            // 杭の軸力が入っていないとき (アプリで開く計算例5 がそう)、軸力へ切り替える案内は荷重 0 の解析へ案内することになるので出さない
            foreach (var pile in model.PileLayoutItems) { pile.AxialForceVL0 = 0; pile.AxialForceVLAdditional = 0; }
            error = vm.ValidateInput()!;
            Assert.IsFalse(error.Contains("荷重の出所を「" + GroupSettlementWithBeamCalculationViewModel.SourceAxialForce),
                "軸力が 0 なのに、杭の軸力へ切り替えるよう案内しています");
            StringAssert.Contains(error, "杭の軸力が入っていない");
            pgs.RectLoads.Remove(extra);

            // 矩形のない杭
            var dropped = pgs.RectLoads.First(r => r.LinkedPileNo > 0);
            pgs.RectLoads.Remove(dropped);
            error = vm.ValidateInput();
            Assert.IsNotNull(error, "矩形のない杭を荷重 0 として解こうとしています");
            StringAssert.Contains(error, $"矩形のない杭が 1 本あります (杭No. {dropped.LinkedPileNo})");

            // 任意矩形だけ (杭に 1 つも対応しない) なら、荷重 0 で解かない
            pgs.RectLoads.Clear();
            pgs.RectLoads.Add(extra);
            Assert.IsNotNull(vm.ValidateInput(), "杭に対応する矩形が 1 つもないのに、荷重 0 のまま解こうとしています");

            // 杭の軸力を荷重にするときは荷重条件の矩形を見ない。ただし軸力が 0 なら解かない
            vm.LoadSource = GroupSettlementWithBeamCalculationViewModel.SourceAxialForce;
            error = vm.ValidateInput();
            Assert.IsNotNull(error, "杭の軸力が 0 のまま、荷重 0 で解こうとしています");
            StringAssert.Contains(error, "杭の軸力の合計が 0 のケースがあります (杭軸力 VL)");
            foreach (var pile in model.PileLayoutItems) pile.AxialForceVL0 = 1000;
            Assert.IsNull(vm.ValidateInput(), "杭の軸力が入っていれば、荷重条件の矩形に関わらず解ける");
        }

        /// <summary>杭の軸力を荷重にするとき、地震時のケースも軸力の合計が 0 なら解かない (ケース名を示す)。</summary>
        [TestMethod]
        public void TheBeamAnalysis_StopsWhenASeismicCaseHasNoAxialForce()
        {
            var (model, _) = IterativeBeamSettlementInvariantTests.Scene();
            if (model == null) return;
            var vm = BeamVm(model);
            model.LoadCasesInput.LoadCasesLevel1 = new System.Collections.ObjectModel.ObservableCollection<LoadCase>(
                [new LoadCase { Level = 1, No = 1, LoadName = "E1", IsAnalysisTarget = true, IsApplicable = true }]);
            foreach (var pile in model.PileLayoutItems)
            {
                pile.AxialForceVL0 = 1000;
                pile.AxialForceLevel1s = [0.0];
            }
            vm.LoadSource = GroupSettlementWithBeamCalculationViewModel.SourceAxialForce;
            vm.AnalyzeLevel1 = true;
            string? error = vm.ValidateInput();
            Assert.IsNotNull(error, "地震時の軸力が 0 のケースを解こうとしています");
            StringAssert.Contains(error, "L1-1: E1");
            Assert.IsFalse(error.Contains("杭軸力 VL"), "軸力の入っている VL まで 0 として挙げています");

            foreach (var pile in model.PileLayoutItems) pile.AxialForceLevel1s = [800.0];
            Assert.IsNull(vm.ValidateInput());
        }

        /// <summary>
        /// 杭ごとの矩形は杭の位置が中心で、位置 (X1〜Y2) は表から書き換えられない。寸法と荷重は書き換えられる。
        /// 以前は位置を書き換えられたが、どちらの解析も中心を杭の位置に置き直して解き、
        /// 基礎梁なしの解析は入力の矩形まで杭の位置へ戻していた (動かした位置が計算に入らず、黙って消えた)。
        /// </summary>
        [TestMethod]
        public void ThePositionOfAPileRect_CannotBeEditedInAnyWay()
        {
            var linked = new RectLoad { X1 = 0, X2 = 1, Y1 = 0, Y2 = 1, LinkedPileNo = 3 };
            var free = new RectLoad { X1 = 0, X2 = 1, Y1 = 0, Y2 = 1 };
            var rules = (PileDesign.Common.IRowReadOnlyMembers)linked;
            foreach (var p in new[] { "X1", "X2", "Y1", "Y2", "CenterX", "CenterY" })
            {
                Assert.IsNotNull(rules.ReadOnlyReason(p), $"杭ごとの矩形の {p} を書き換えられます");
                Assert.IsNull(((PileDesign.Common.IRowReadOnlyMembers)free).ReadOnlyReason(p), $"任意矩形の {p} まで書き換えられなくなっています");
            }
            foreach (var p in new[] { "DX", "DY", "QAInput" })
                Assert.IsNull(rules.ReadOnlyReason(p), $"杭ごとの矩形の {p} (寸法・荷重) が書き換えられなくなっています");

            // 表の列から見ても同じ (列のバインドのパスで引く)
            var captured = XamlSmokeTestSupport.RunOnStaThread(() =>
            {
                var x1 = new System.Windows.Controls.DataGridTextColumn { Binding = new System.Windows.Data.Binding("X1") };
                var dx = new System.Windows.Controls.DataGridTextColumn { Binding = new System.Windows.Data.Binding("DX") };
                Assert.IsNotNull(PileDesign.Common.EnhancedDataGrid.CellReadOnlyReason(linked, x1));
                Assert.IsNull(PileDesign.Common.EnhancedDataGrid.CellReadOnlyReason(free, x1));
                Assert.IsNull(PileDesign.Common.EnhancedDataGrid.CellReadOnlyReason(linked, dx));
            }, out bool timedOut);
            if (timedOut) { Assert.Inconclusive("60 秒以内に終わらなかったためスキップ"); return; }
            if (captured != null) Assert.Fail($"{captured.GetType().Name}: {captured.Message}\n{captured.StackTrace}");

            // 編集・貼り付け・塗り潰し・クリアのどれも、行ごとの読み取り専用を見る (1 つでも列の IsReadOnly だけだと、そこから書き換わる)
            string grid = TestSource.Read("Graphics_r1", "Common", "EnhancedDataGrid.cs");
            StringAssert.Contains(grid, "protected override void OnBeginningEdit(");
            Assert.AreEqual(0, Regex.Matches(grid, Regex.Escape("if (col.IsReadOnly) continue;")).Count,
                "列の IsReadOnly だけを見て書き込む箇所が残っています (行ごとの読み取り専用を飛ばす)");
            Assert.IsTrue(Regex.Matches(grid, Regex.Escape("CellReadOnlyReason(item, col)")).Count >= 4,
                "貼り付け・塗り潰し (2 か所)・クリアのどこかで行ごとの読み取り専用を見ていません");

            string xaml = TestSource.Read("Graphics_r1", "Views", "GroupSettlementWindow.xaml");
            Assert.AreEqual(4, Regex.Matches(xaml, Regex.Escape("CellStyle=\"{StaticResource RectPositionCellStyle}\"")).Count,
                "X1〜Y2 の列が、杭ごとの矩形を読み取り専用として見せていません");
        }

        /// <summary>
        /// 基礎梁ありの解析は、同じ杭に紐付く矩形が複数あれば解かずに止める (荷重の出所に関わらず)。
        /// 以前は荷重を合算し、寸法は先頭の矩形のものを黙って使っていた。
        /// </summary>
        [TestMethod]
        public void TheBeamAnalysis_StopsWhenAPileHasTwoRects()
        {
            var (model, ppi) = IterativeBeamSettlementInvariantTests.Scene();
            if (model == null) return;
            foreach (var sp in model.ElementDivision.SoilPiles) sp.GroupPileLoadDia = 1.0;
            var pgs = model.PileGroupSettlement;
            pgs.LoadingType = "個別矩形";
            var vm = BeamVm(model);
            Assert.IsNull(vm.ValidateInput(), "前提: 杭ごとの矩形なら解ける");

            var original = pgs.RectLoads.First(r => r.LinkedPileNo > 0);
            var copy = original.Clone();
            copy.DX = original.DX * 2;
            pgs.RectLoads.Add(copy);

            string? error = vm.ValidateInput();
            Assert.IsNotNull(error, "同じ杭の矩形が 2 つあるのに解こうとしています");
            StringAssert.Contains(error, $"杭No.{original.LinkedPileNo}");
            StringAssert.Contains(error, $"{copy.DX:F3}×", "それぞれの寸法を示していません");

            vm.LoadSource = GroupSettlementWithBeamCalculationViewModel.SourceAxialForce;
            StringAssert.Contains(vm.ValidateInput(), "同じ杭に紐付く矩形荷重が複数あります",
                "杭の軸力でも、矩形の寸法は荷重条件から読むので止めること");

            var result = IterativeBeamSettlementService.Run(model, ppi, "検査");
            Assert.IsFalse(result.Converged);
            Assert.IsTrue(result.Log.Any(l => l.StartsWith("[ERROR] 同じ杭に紐付く矩形荷重が複数あります")),
                "解析の側でも受け付けていません (画面を通らない呼び出し)");
        }

        /// <summary>実行の前に、解析方法・荷重の出所・対象ケース・荷重合計をまとめて示す。杭の軸力では荷重条件の荷重を使わないと書く。</summary>
        [TestMethod]
        public void TheBeamWindow_SummarizesWhatItWillSolve()
        {
            var (model, _) = IterativeBeamSettlementInvariantTests.Scene();
            if (model == null) return;
            foreach (var sp in model.ElementDivision.SoilPiles) sp.GroupPileLoadDia = 1.0;
            model.PileGroupSettlement.LoadingType = "個別矩形";
            var vm = BeamVm(model);
            double total = model.PileGroupSettlement.RectLoads.Where(r => r.LinkedPileNo > 0).Sum(r => r.QA);

            string s = vm.RunSummaryText;
            StringAssert.Contains(s, "解析方法: 基礎梁あり");
            StringAssert.Contains(s, "荷重の出所: 荷重条件の矩形荷重（VL）");
            StringAssert.Contains(s, "解くケース 1 件");
            StringAssert.Contains(s, $"荷重合計 (VL): {total:F1} kN");
            Assert.IsFalse(s.Contains("使いません"));

            var raised = new System.Collections.Generic.List<string?>();
            vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
            vm.LoadSource = GroupSettlementWithBeamCalculationViewModel.SourceAxialForce;
            CollectionAssert.Contains(raised, nameof(vm.RunSummaryText), "荷重の出所を変えてもまとめが更新されません");
            s = vm.RunSummaryText;
            StringAssert.Contains(s, "荷重の出所: 杭の軸力（VL・L1・L2）");
            StringAssert.Contains(s, "荷重条件タブの矩形荷重 (手入力の荷重を含む) は使いません");
            StringAssert.Contains(s, $"荷重合計 (VL): {model.PileLayoutItems.Sum(p => p.AxialForceVL):F1} kN");

            string xaml = TestSource.Read("Graphics_r1", "Views", "GroupSettlementWithBeamWindow.xaml");
            StringAssert.Contains(xaml, "Text=\"{Binding RunSummaryText}\"");
            Assert.IsTrue(xaml.IndexOf("RunSummaryText") < xaml.IndexOf("ExecuteAnalysisCommand"), "まとめは実行ボタンの上に置く");
        }

        /// <summary>
        /// 群杭沈下ウィンドウを開くボタン (F8 も) は、初めて開くときは土層タブを出し、開いていればタブを変えない。
        /// 直す場所を見せるとき (実行できない理由を出す前) は、開いていても指定のタブへ移る。
        /// </summary>
        [TestMethod]
        public void OpeningTheWindow_StartsOnTheSoilLayersTab()
        {
            string src = TestSource.Read("Graphics_r1", "Views", "MainWindow.xaml.cs");
            int start = src.IndexOf("private void ButtonGroupPileSettlement_Click(");
            Assert.IsTrue(start > 0, "前提: 開くボタンの処理が見つかりません");
            string body = src[start..src.IndexOf("}", start)];
            StringAssert.Contains(body, "ShowGroupSettlementWindow(MainWindowViewModel.GroupSettlementInputTab.SoilLayers, keepTabIfOpen: true)");
            StringAssert.Contains(src, "if (keepTabIfOpen) return;");
            StringAssert.Contains(src, "ActivateGroupSettlementInputTabAction = tab => ShowGroupSettlementWindow(tab);",
                "直す場所を見せるときは、開いていても指定のタブへ移ること");
        }

        [TestMethod]
        public void TheWindow_HasOneLoadConditionTab_AndAnAnalysisTabWithBeamChoice()
        {
            string xaml = TestSource.Read("Graphics_r1", "Views", "GroupSettlementWindow.xaml");
            StringAssert.Contains(xaml, "<TabItem Header=\"荷重条件\"");
            StringAssert.Contains(xaml, "<TabItem Header=\"解析\"");
            Assert.IsFalse(xaml.Contains("Header=\"解析（一般）\"") || xaml.Contains("Header=\"解析（反復）\""), "旧いタブが残っています");
            Assert.AreEqual(1, Regex.Matches(xaml, Regex.Escape("ItemsSource=\"{Binding CurrentInputModel.PileGroupSettlement.RectLoads")).Count,
                "矩形荷重の表が 1 つではありません (同じ荷重を 2 か所で編集させない)");
            StringAssert.Contains(xaml, "Binding=\"{Binding QASource, Mode=OneWay}\" Header=\"出所\"");
            // 出所の列と杭ごとの矩形の説明は、杭に紐付く矩形がある荷重タイプ (個別矩形系) だけで出す
            Assert.AreEqual(2, Regex.Matches(xaml, Regex.Escape("Converter={StaticResource VisibilityConverter}, ConverterParameter='個別矩形,個別矩形（基礎梁考慮）'")).Count,
                "出所の列か杭ごとの矩形の説明が、個別十字・任意矩形でも出ます");
            StringAssert.Contains(xaml, "Command=\"{Binding RebuildRectLoadsFromAxialForceCommand}\"");
            StringAssert.Contains(xaml, "Content=\"基礎梁なし\"");
            StringAssert.Contains(xaml, "Content=\"基礎梁あり\"");
            StringAssert.Contains(xaml, "<TextBlock Text=\"基礎梁なしで解析\"");
            // 基礎梁ありはこのボタンで解析画面を開くだけ (荷重の出所・ケースを選んでから実行する)。「で解析」だと押すと解けると読める
            StringAssert.Contains(xaml, "<TextBlock Text=\"基礎梁ありの解析設定へ…\"");
            Assert.IsFalse(xaml.Contains("QA は収束値で更新されます") || xaml.Contains("反復計算により自動収束されます"),
                "反復解析が入力の荷重を書き換えるという古い説明が残っています (1.0.33-beta から入力と結果を分けて持っている)");

            string main = TestSource.Read("Graphics_r1", "Views", "MainWindow.xaml");
            StringAssert.Contains(main, "解析（基礎梁なし）");
            StringAssert.Contains(main, "解析（基礎梁あり）");
        }
    }
}
