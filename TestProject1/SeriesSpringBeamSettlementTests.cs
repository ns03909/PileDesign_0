using Microsoft.VisualStudio.TestTools.UnitTesting;
using PileDesign.FEM;
using PileDesign.Models.InputData;
using PileDesign.Models.Results;
using PileDesign.Services;
using PileDesign.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;

namespace TestProject1
{
    /// <summary>
    /// 群杭沈下解析（基礎梁あり）の杭頭ばねを、単杭沈下と群杭沈下の<b>直列</b>にした解き方 (2026-12-06) を確かめる。
    ///
    /// <para>以前は杭頭ばねを群杭沈下だけから決め (ki = Pi / S1i)、検定では柱軸力での単杭沈下を足していた。
    /// 別々の荷重配分で求めた 2 つの沈下の和で、単杭沈下の大きい杭から荷重が逃げる効果が入らなかった。
    /// 利用者の判断で解き方ごと改めた: ki = Pi / (S1i + Ssi)、Ssi は単杭沈下の荷重-沈下曲線を Pi で補間した値。</para>
    ///
    /// <list type="bullet">
    /// <item>収束した杭頭の沈下は、同じ荷重での群杭沈下と単杭沈下の和になっている</item>
    /// <item>単杭沈下を柔らかくした杭は荷重を手放す (再配分の向き)</item>
    /// <item>曲線が無い・曲線の範囲を超える荷重・単杭沈下の結果が古いときは解かない</item>
    /// <item>検定・計算書は記録の単杭沈下 (再配分後の荷重での値) を足す。柱軸力での単杭沈下を足さない</item>
    /// <item>単杭沈下をやり直すと基礎梁ありの結果は古くなる。以前の版の結果は開くと再解析が必要になる</item>
    /// </list>
    /// </summary>
    [TestClass]
    public class SeriesSpringBeamSettlementTests
    {
        private bool _unattended;
        [TestInitialize] public void Init() { _unattended = MessageService.IsUnattended; MessageService.IsUnattended = true; }
        [TestCleanup] public void Cleanup() => MessageService.IsUnattended = _unattended;

        private const double Tol = 1e-6;

        // ===== 解析 =====

        /// <summary>
        /// 収束した結果で、杭ごとに次が成り立つこと。
        /// 単杭沈下 Ss は返した荷重 P で曲線を引いた値、ばね k = P / (S1 + Ss)、杭頭の沈下 S2 = S1 + Ss。
        /// </summary>
        [TestMethod]
        public void AtConvergence_ThePileHeadSettlementIsTheGroupPlusTheSinglePileSettlement()
        {
            var (model, ppi) = IterativeBeamSettlementInvariantTests.Scene();
            if (model == null) return;

            var r = IterativeBeamSettlementService.Run(model, ppi, "検査", maxIter: 200, tol: Tol);
            Assert.IsNull(r.Failure, r.Failure);
            Assert.IsTrue(r.Converged, $"収束しませんでした (残差 {r.FinalResidual:E3})");

            double maxS2 = r.BeamSettlement.Values.Max(Math.Abs);
            int checkedPiles = 0;
            foreach (var pile in model.PileLayoutItems)
            {
                int no = pile.PileNo;
                double p = r.PileReactions[no], s1 = r.SteinbrennerSettlement[no], ss = r.SinglePileSettlement[no];
                double s2 = r.BeamSettlement[no], k = r.SpringStiffness[no];
                Assert.IsTrue(p > 0, $"(前提) 杭No.{no} が押込みでない ({p:F1} kN)");

                double? expected = VerticalLoadTransferMethod.PileTopSettlementAt(pile.SoilPileAt(model)!.LoadDisplacements, p, out bool above);
                Assert.IsFalse(above);
                Assert.AreEqual(expected!.Value, ss, 1e-12, $"杭No.{no}: 単杭沈下が返した荷重で曲線を引いた値と違います");
                Assert.IsTrue(ss > 0, $"杭No.{no}: 単杭沈下が 0 です (ばねに入っていない)");

                Assert.AreEqual(p / (s1 + ss), k, k * 1e-9, $"杭No.{no}: ばねが群杭沈下と単杭沈下の直列になっていません");
                Assert.AreEqual(s1 + ss, s2, maxS2 * 1e-4, $"杭No.{no}: 杭頭の沈下が群杭沈下と単杭沈下の和になっていません");
                checkedPiles++;
            }
            TestSource.AssertScanned(checkedPiles, 4, "見比べた杭");
        }

        /// <summary>
        /// 1 本の杭の単杭沈下だけを 10 倍柔らかくすると、その杭の反力は減り、ほかの杭が受け持つ (荷重の合計は同じ)。
        /// 以前の解き方 (ばねが群杭沈下だけ) では単杭沈下が再配分に入らず、反力は変わらなかった。
        /// </summary>
        [TestMethod]
        public void ASofterSinglePile_PassesItsLoadToTheOtherPiles()
        {
            var (baseModel, ppi) = IterativeBeamSettlementInvariantTests.Scene();
            var (softModel, ppi2) = IterativeBeamSettlementInvariantTests.Scene();
            if (baseModel == null || softModel == null) return;

            // 対象の杭にだけ、柔らかい曲線の土層-杭セットを持たせる (ほかの杭とセットを共有しているので複製する)
            var target = softModel.PileLayoutItems[0];
            var own = target.SoilPileAt(softModel)!.DeepCopy();
            own.LoadDisplacements = SinglePileCurveFixture.Linear(
                SinglePileCurveFixture.DefaultStiffness_kN_per_mm / 10.0, SinglePileCurveFixture.DefaultMaxLoad_kN);
            softModel.ElementDivision.SoilPiles.Add(own);
            target.SoilPileAltNo = softModel.ElementDivision.SoilPiles.Count;

            var stiff = IterativeBeamSettlementService.Run(baseModel, ppi, "基準", maxIter: 200, tol: Tol);
            var soft = IterativeBeamSettlementService.Run(softModel, ppi2, "柔らかい杭", maxIter: 200, tol: Tol);
            Assert.IsTrue(stiff.Converged && soft.Converged, "(前提) どちらも収束する");

            int no = target.PileNo;
            Assert.IsTrue(soft.PileReactions[no] < stiff.PileReactions[no] * 0.99,
                $"単杭沈下を柔らかくした杭No.{no} の反力が減りません ({stiff.PileReactions[no]:F1} → {soft.PileReactions[no]:F1} kN)。"
                + "単杭沈下が杭頭ばねに入っていない可能性があります");
            Assert.IsTrue(soft.SinglePileSettlement[no] > stiff.SinglePileSettlement[no],
                "柔らかくした杭の単杭沈下が増えていません");
            Assert.AreEqual(ppi2.Values.Sum(), soft.PileReactions.Values.Sum(), ppi2.Values.Sum() * 1e-6,
                "荷重の合計と反力の合計が釣り合っていません");
            // ほかの杭のどれかが荷重を引き受けている
            Assert.IsTrue(soft.PileReactions.Where(kv => kv.Key != no).Any(kv => kv.Value > stiff.PileReactions[kv.Key]),
                "手放した荷重をどの杭も受け持っていません");
        }

        /// <summary>単杭沈下の曲線が無い杭があれば解かない (群杭沈下だけで代わりに解かない。利用者の判断)。</summary>
        [TestMethod]
        public void WithoutASinglePileCurve_TheCaseIsNotSolved()
        {
            var (model, ppi) = IterativeBeamSettlementInvariantTests.Scene();
            if (model == null) return;
            model.PileLayoutItems[0].SoilPileAt(model)!.LoadDisplacements = [];

            var r = IterativeBeamSettlementService.Run(model, ppi, "検査");
            Assert.IsFalse(r.Converged);
            Assert.IsNotNull(r.Failure, "曲線が無いのに解析しています");
            StringAssert.Contains(r.Failure, "単杭沈下解析を先に実行してください");
            Assert.AreEqual(0, r.PileReactions.Count, "解かないはずの結果を持ち帰っています");

            // 解析画面も実行の前に止める
            foreach (var pile in model.PileLayoutItems) pile.AxialForceVL0 = 1000;
            using var main = new MainWindowViewModel { CurrentInputModel = model };
            var vm = new GroupSettlementWithBeamCalculationViewModel(main)
            {
                LoadSource = GroupSettlementWithBeamCalculationViewModel.SourceAxialForce,
                AnalyzeVL = true,
            };
            StringAssert.Contains(vm.ValidateInput() ?? "", "単杭沈下解析を先に実行してください");
        }

        /// <summary>
        /// 杭頭荷重が単杭沈下の曲線の範囲を超えたら、そのケースは失敗にする (曲線の端で止めると、その杭が実際より
        /// 硬く見えて荷重を集めるため。利用者の判断)。
        /// </summary>
        [TestMethod]
        public void ALoadBeyondTheSinglePileCurve_FailsTheCase()
        {
            var (model, ppi) = IterativeBeamSettlementInvariantTests.Scene();
            if (model == null) return;
            SinglePileCurveFixture.AttachLinear(model, maxLoad_kN: 500.0);   // 柱軸力は 1000 kN

            var r = IterativeBeamSettlementService.Run(model, ppi, "検査");
            Assert.IsFalse(r.Converged, "曲線の範囲を超えた荷重で「収束」としています");
            Assert.IsNotNull(r.Failure);
            StringAssert.Contains(r.Failure, "荷重-沈下曲線の範囲");
        }

        /// <summary>単杭沈下の結果が入力の変更前のものなら、基礎梁ありは解かない (古い曲線でばねを作らない)。</summary>
        [TestMethod]
        public void AStaleSinglePileResult_StopsTheBeamAnalysis()
        {
            var (model, _) = IterativeBeamSettlementInvariantTests.Scene();
            if (model == null) return;
            foreach (var pile in model.PileLayoutItems) pile.AxialForceVL0 = 1000;
            using var main = new MainWindowViewModel { CurrentInputModel = model };
            main.IsVerticalAnalysisDone = true;
            main.MarkSettlementResultsCurrent(SettlementAnalyses.SinglePile);
            var vm = new GroupSettlementWithBeamCalculationViewModel(main)
            {
                LoadSource = GroupSettlementWithBeamCalculationViewModel.SourceAxialForce,
                AnalyzeVL = true,
            };
            Assert.IsNull(vm.ValidateInput(), "(前提) 単杭沈下が最新なら入力の検査を通る");

            main.MarkInputChangedSinceAnalysis(MainWindowViewModel.AnalysisInputScope.All, "杭の軸力");
            Assert.IsTrue(main.IsSettlementResultStale(SettlementAnalyses.SinglePile), "(前提) 単杭沈下が古くなる");
            StringAssert.Contains(vm.ValidateInput() ?? "", "単杭沈下解析をやり直してから");
        }

        /// <summary>単杭沈下をやり直すと、その曲線でばねを作った基礎梁ありの結果は古くなる。</summary>
        [TestMethod]
        public void RerunningTheSinglePileSettlement_MakesTheBeamAwareGroupResultStale()
        {
            var input = Build();
            input.PileGroupSettlement.CaseRecords.Add(BeamAware("VL", group: [3, 3, 3], single: [4, 5, 6]));
            using var vm = new MainWindowViewModel { CurrentInputModel = input };
            input.AttachViewModel(vm);
            vm.IsVerticalAnalysisDone = true;
            vm.MarkSettlementResultsCurrent(SettlementAnalyses.SinglePile);
            vm.MarkSettlementResultsCurrent(SettlementAnalyses.GroupWithBeam);
            Assert.IsFalse(vm.IsSettlementResultStale(SettlementAnalyses.GroupWithBeam), "(前提)");

            vm.MarkSettlementResultsCurrent(SettlementAnalyses.SinglePile);
            Assert.IsTrue(vm.IsSettlementResultStale(SettlementAnalyses.GroupWithBeam),
                "単杭沈下をやり直したのに、前の曲線でばねを作った基礎梁ありの結果が「最新」のままです");
        }

        // ===== 検定・計算書 =====

        /// <summary>
        /// 単杭沈下を含めて解いた記録を足すときは、記録の単杭沈下 (再配分後の荷重での値) を使う。
        /// 柱軸力での単杭沈下 (杭の SinglePileSettlementVL) は足さない (足すと単杭沈下を二重に数える)。
        /// 以前の版の記録は、以前と同じく柱軸力での単杭沈下を足す (値は変えない)。
        /// </summary>
        [TestMethod]
        public void TheChecksAddTheSinglePileSettlementHeldByTheBeamAwareRecord()
        {
            var input = Build();
            var series = BeamAware("VL", group: [3, 3, 3], single: [4, 5, 6]);
            var legacy = BeamAware("VL", group: [3, 3, 3], single: null);
            var pile1 = input.PileLayoutItems[0];   // 柱軸力での単杭沈下は 10 mm

            var parts = PileSettlementComposition.Compose(input, pile1, series, includeGroup: true);
            Assert.IsTrue(parts.HasSingle && parts.HasGroup);
            Assert.AreEqual(4.0, parts.Single_mm, 1e-9, "記録の単杭沈下を使っていません");
            Assert.AreEqual(7.0, parts.Total_mm!.Value, 1e-9);
            Assert.AreEqual(0.007, parts.Sum_m, 1e-12);

            var old = PileSettlementComposition.Compose(input, pile1, legacy, includeGroup: true);
            Assert.AreEqual(10.0, old.Single_mm, 1e-9, "以前の版の記録の値が変わりました");
            Assert.AreEqual(13.0, old.Total_mm!.Value, 1e-9);

            // 沈下量の検定
            input.FundamentalInput.EvaluateSettlement = true;
            input.FundamentalInput.AllowableSettlement_mm = 100;
            input.PileGroupSettlement.CaseRecords.Add(series);
            var items = PileSettlementEvaluator.Evaluate(input);
            CollectionAssert.AreEqual(new[] { 7.0, 8.0, 9.0 },
                items.OrderBy(i => i.PileNo).Select(i => Math.Round(i.Response, 9)).ToArray(),
                "沈下量の検定が記録の単杭沈下と群杭沈下の和になっていません");
        }

        /// <summary>
        /// 杭頭変形角も記録の単杭沈下で求める。柱軸力が曲線の範囲を超えた杭 (柱軸力での単杭沈下は下限) があっても、
        /// 記録の値は再配分後の荷重で範囲内に求めたものなので判定する。
        /// </summary>
        [TestMethod]
        public void TheDeformationAngleUsesTheRecordAndIgnoresTheColumnLoadCurveLimit()
        {
            var input = Build();
            input.PileLayoutItems[0].SinglePileSettlementVLBeyondCurve = true;   // 柱軸力では曲線の範囲外
            input.PileGroupSettlement.CaseRecords.Add(BeamAware("VL", group: [3, 3, 3], single: [4, 5, 6]));

            var items = SettlementDeformationAngleEvaluator.Evaluate(input);
            var item = items.Single();
            Assert.IsNull(item.UnavailableReason, item.UnavailableReason);
            // 杭は 0, 5, 10 m に並ぶ。和は 7 / 8 / 9 mm なので、どの組も 1 mm / 5 m
            Assert.AreEqual(0.001 / 5.0, item.Response, 1e-12);

            // 以前の版の記録なら、柱軸力での単杭沈下 (下限) を使うので判定しない (以前と同じ)
            input.PileGroupSettlement.CaseRecords.Clear();
            input.PileGroupSettlement.CaseRecords.Add(BeamAware("VL", group: [3, 3, 3], single: null));
            var legacyItem = SettlementDeformationAngleEvaluator.Evaluate(input).Single();
            Assert.IsNotNull(legacyItem.UnavailableReason);
        }

        /// <summary>計算書の各杭位置の沈下量一覧も記録の単杭沈下を使い、何の値かを注記する。以前の版の記録は再解析が必要と書く。</summary>
        [TestMethod]
        public void TheReportTableUsesTheRecordAndSaysWhatTheValuesAre()
        {
            var input = Build();
            input.PileGroupSettlement.CaseRecords.Add(BeamAware("VL", group: [3, 3, 3], single: [4, 5, 6]));
            string text = ReportText(input);
            StringAssert.Contains(text, "7.000", "合計沈下量が記録の単杭沈下と群杭沈下の和になっていません");
            Assert.IsFalse(text.Contains("13.000"), "柱軸力での単杭沈下を足しています");
            StringAssert.Contains(text, "単杭沈下と群杭沈下のばねの直列");

            var legacyInput = Build();
            legacyInput.PileGroupSettlement.CaseRecords.Add(BeamAware("VL", group: [3, 3, 3], single: null));
            StringAssert.Contains(ReportText(legacyInput), "再解析が必要である");
        }

        // ===== 以前の版の結果 =====

        /// <summary>
        /// 以前の版で保存した基礎梁ありの結果は、開くと「再解析が必要」になり、読込の知らせに出る。値はそのまま。
        /// 今の版の結果は、単杭沈下の内訳まで往復し、開いても古くならない。
        /// </summary>
        [TestMethod]
        public void OpeningALegacyBeamAwareResult_AsksForReanalysis_AndKeepsTheValues()
        {
            var legacy = SaveAndReopen(BeamAware("VL", group: [3, 3, 3], single: null));
            Assert.IsTrue(legacy.IsSettlementResultStale(SettlementAnalyses.GroupWithBeam),
                "以前の版の基礎梁ありの結果を開いても「再解析が必要」になりません");
            Assert.IsTrue(legacy.LastLoadCompatibility?.Entries.Any(e => e.Text == LegacySettlementMigration.LegacyBeamAwareNotice) == true,
                "読込の知らせに出ていません");
            var rec = legacy.CurrentInputModel!.PileGroupSettlement.CaseRecords.Single(r => r.IsBeamAware);
            Assert.IsTrue(rec.IsLegacyBeamAware);
            Assert.AreEqual(3.0, rec.PileSettlements_mm[1], 1e-12, "以前の値が変わりました");

            var current = SaveAndReopen(BeamAware("VL", group: [3, 3, 3], single: [4, 5, 6]));
            Assert.IsFalse(current.IsSettlementResultStale(SettlementAnalyses.GroupWithBeam), "今の版の結果まで古くしています");
            var rec2 = current.CurrentInputModel!.PileGroupSettlement.CaseRecords.Single(r => r.IsBeamAware);
            Assert.IsTrue(rec2.IncludesSinglePile, "単杭沈下の内訳が保存・読込で消えました");
            Assert.AreEqual(5.0, rec2.SinglePileSettlements_mm![2], 1e-12);
        }

        // ===== 道具 =====

        /// <summary>杭 3 本 (0 / 5 / 10 m に並ぶ。柱軸力での単杭沈下 10 / 20 / 30 mm、荷重-沈下曲線あり)。</summary>
        private static InputModel Build()
        {
            var input = new InputModel();
            input.AttachViewModel(new MainWindowViewModel { CurrentInputModel = input });
            input.FundamentalInput ??= new FundamentalInput();
            input.PileLayoutItems ??= [];
            for (int i = 1; i <= 3; i++)
                input.PileLayoutItems.Add(new PileLayoutDataItem
                {
                    PileNo = i, No = i, PileBodyNo = 1, SoilPileAltNo = 1, X = 5.0 * (i - 1), AxialForceVL0 = 1000,
                    SinglePileSettlementVL = 0.010 * i,
                });
            var soilPile = new SoilPile { LoadDisplacements = SinglePileCurveFixture.Linear(100.0, 1.0e5) };
            input.ElementDivision ??= new ElementDivision();
            input.ElementDivision.SoilPiles = [soilPile];
            input.PileGroupSettlement ??= new PileGroupSettlement();
            input.PileGroupSettlement.CaseRecords ??= [];
            return input;
        }

        /// <summary>基礎梁ありの記録。<paramref name="single"/> が null なら以前の版の記録 (単杭沈下の内訳なし)。</summary>
        private static GroupSettlementCaseRecord BeamAware(string name, double[] group, double[]? single) => new()
        {
            LoadCaseName = name,
            LoadingType = "個別矩形（基礎梁考慮）",
            IsBeamAware = true,
            IsConverged = true,
            PileSettlements_mm = group.Select((v, i) => (No: i + 1, v)).ToDictionary(x => x.No, x => x.v),
            SinglePileSettlements_mm = single?.Select((v, i) => (No: i + 1, v)).ToDictionary(x => x.No, x => x.v),
            PileReactions_kN = group.Select((_, i) => i + 1).ToDictionary(n => n, _ => 1000.0),
            SpringStiffness = group.Select((_, i) => i + 1).ToDictionary(n => n, _ => 1.0e5),
        };

        private static string ReportText(InputModel input)
        {
            var doc = new PileDesign.Output.WordDocument(input, null!, null!);
            var body = new DocumentFormat.OpenXml.Wordprocessing.Body();
            doc.AddPileSettlementTable(body);
            return body.InnerText;
        }

        private static MainWindowViewModel SaveAndReopen(GroupSettlementCaseRecord record)
        {
            var input = Build();
            input.PileGroupSettlement.CaseRecords.Add(record);
            var vm = new MainWindowViewModel { CurrentInputModel = input };
            input.AttachViewModel(vm);
            var files = (FileOperationService)typeof(MainWindowViewModel)
                .GetField("_fileOperationService", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .GetValue(vm)!;
            var prepared = files.PrepareSave(vm.CurrentInputModel, vm.CurrentModel, vm.VerticalBeamCaseResults?.ToList(),
                vm.CurrentResultSet?.InputSnapshot, vm.CurrentResultSet?.CapturedAt,
                PileDesign.Models.PileFemLinkTable.Build(vm.CurrentResultSet?.InputSnapshot, vm.CurrentResultSet?.AnaModel),
                vm.IsElementSplit, vm.InputChangedSinceAnalysis, analysisRunRecords: vm.CurrentResultSet?.RunRecords,
                staleSettlementResults: MainWindowViewModel.SettlementAnalysisKeys(vm.StaleSettlementAnalyses));
            Assert.IsNull(prepared.Error, prepared.Error?.ToString());
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"SeriesSpring_{Guid.NewGuid():N}.pdjson");
            System.IO.File.WriteAllBytes(path, prepared.Payload!.ToArray());
            try
            {
                var data = files.LoadProjectData(path);
                var opened = new MainWindowViewModel();
                opened.ApplyLoadedProjectData(data, null, "読込が完了しました。");
                return opened;
            }
            finally { System.IO.File.Delete(path); }
        }
    }
}
