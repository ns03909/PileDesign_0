using Microsoft.VisualStudio.TestTools.UnitTesting;
using PileDesign.Common;
using PileDesign.FEM;
using PileDesign.Models.InputData;
using PileDesign.Models.Results;
using PileDesign.Services;
using PileDesign.ViewModels;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Reflection;

namespace TestProject1
{
    /// <summary>
    /// 沈下種別は、群杭沈下の基礎梁なし・ありのどちらの記録を使うかを名前で決め、描く記録もそれに従うこと (2026-12-06)。
    ///
    /// <para>以前は種別に基礎梁ありが無く、群杭沈下の記録はリボンの「群杭沈下」(基礎梁なし / 基礎梁あり) で表示中のものを使っていた。
    /// <list type="bullet">
    /// <item>基礎梁ありを表示中だと、「群杭（基礎梁なし）」「単杭＋群杭（基礎梁なし）」の名前で基礎梁ありの記録を描いた。</item>
    /// <item>基礎梁の変形と沈下応力も、種別を問わず基礎梁ありの記録を描いた (「単杭（基礎梁考慮）」の名前で)。</item>
    /// <item>基礎梁ありの杭頭の沈下 (単杭沈下＋群杭沈下) を、グラフでは「群杭（基礎梁あり）」と呼んでいた。</item>
    /// </list></para>
    /// </summary>
    [TestClass]
    public class SettlementTypeRouteTests
    {
        private const string BeamAwareLoadingType = "個別矩形（基礎梁考慮）";

        private static GroupSettlementCaseRecord Record(bool beamAware, double group_mm, double? single_mm = null) => new()
        {
            LoadCaseName = "VL",
            CaseKey = ResultCaseIdentity.LongTerm(),
            LoadingType = beamAware ? BeamAwareLoadingType : "任意矩形",
            IsBeamAware = beamAware,
            IsConverged = true,
            PileSettlements_mm = new Dictionary<int, double> { [1] = group_mm },
            SinglePileSettlements_mm = single_mm is double s ? new Dictionary<int, double> { [1] = s } : null,
        };

        /// <summary>
        /// 単杭沈下・群杭沈下（基礎梁なし）・単杭沈下（基礎梁考慮）を解き、群杭沈下は基礎梁なし (常時 3 mm) と
        /// 基礎梁あり (常時 群杭 30 mm + 単杭 4 mm) の 2 つの記録を持つ画面。単杭沈下（基礎梁考慮）は常時 5 mm。
        /// </summary>
        private static (MainWindowViewModel Vm, InputModel Input, GroupSettlementCaseRecord NonBeam, GroupSettlementCaseRecord Beam, VerticalBeamCaseResult Vb) Scene()
        {
            var input = new InputModel
            {
                LoadCasesInput = new LoadCasesInput { LoadCasesLevel1 = [], LoadCasesLevel2 = [], LoadCombinations = [] },
                PileGroupSettlement = new PileGroupSettlement(),
                PileLayoutItems = [new PileLayoutDataItem { No = 1, PileNo = 1, X = 0, Y = 0 }],
            };
            var vm = new MainWindowViewModel { CurrentInputModel = input };
            input.AttachViewModel(vm);

            var nonBeam = Record(beamAware: false, group_mm: 3.0);
            var beam = Record(beamAware: true, group_mm: 30.0, single_mm: 4.0);
            input.PileGroupSettlement.CaseRecords.Add(nonBeam);
            input.PileGroupSettlement.CaseRecords.Add(beam);
            input.PileGroupSettlement.ActiveLoadingType = "任意矩形";
            input.PileGroupSettlement.ActiveCaseIndex = 0;

            var vb = new VerticalBeamCaseResult { LoadCaseName = "VL (常時+追加)" };
            vb.PileResults.Add(new VerticalBeamPileResult(1, 0, 0, 100, 100, 5.0));
            vm.VerticalBeamCaseResults = new ObservableCollection<VerticalBeamCaseResult> { vb };

            vm.IsVerticalAnalysisDone = true;
            vm.IsGroupPileSettlementAnalysisDone = true;
            vm.IsVerticalBeamAnalysisDone = true;
            vm.SelectedLoadCaseName = "VL";
            return (vm, input, nonBeam, beam, vb);
        }

        /// <summary>リボンの「群杭沈下」を種別を通さずに切り替える (利用者が切り替えたのと同じ: 種別のつなぎ替えは経路の側で起きる)。</summary>
        private static void ShowRouteWithoutLinking(InputModel input, bool beamAware)
        {
            var pgs = input.PileGroupSettlement;
            pgs.ActiveLoadingType = beamAware ? BeamAwareLoadingType : "任意矩形";
            pgs.ActiveCaseIndex = beamAware ? 1 : 0;
        }

        [TestMethod]
        public void TheBeamAwareTypesAreNamedForWhatTheyAdd()
        {
            Assert.AreEqual("群杭（基礎梁あり）", SettlementTypeNames.Type(SettlementTypeNames.GroupWithBeam));
            Assert.AreEqual("単杭＋群杭（基礎梁あり）", SettlementTypeNames.Type(SettlementTypeNames.SingleGroupWithBeam));
            Assert.AreEqual("沈下 群杭（基礎梁あり）", SettlementTypeNames.Graph(SettlementTypeNames.GraphGroupWithBeam));
            Assert.AreEqual("沈下 単杭＋群杭（基礎梁あり）", SettlementTypeNames.Graph("沈下 杭矩形(基礎梁考慮)"),
                "杭頭の沈下 (単杭沈下＋群杭沈下) を群杭だけの名前で呼んでいます");

            // 凡例の題は長い種別から照合する (「群杭(基礎梁あり)…」を「群杭」と読むと「群杭（基礎梁なし）の(基礎梁あり)…」になる)
            Assert.AreEqual("群杭（基礎梁あり）の沈下部材角", SettlementTypeNames.Title(SettlementTypeNames.GroupWithBeamAngleContent));
            Assert.AreEqual("単杭＋群杭（基礎梁あり）の沈下部材角", SettlementTypeNames.Title(SettlementTypeNames.SingleGroupWithBeamAngleContent));
            Assert.AreEqual("単杭＋群杭（基礎梁あり）の沈下梁応力", SettlementTypeNames.Title(SettlementTypeNames.SingleGroupWithBeamBeamForceContent));
            Assert.AreEqual("群杭（基礎梁なし）の沈下部材角", SettlementTypeNames.Title("群杭沈下部材角"));
        }

        [TestMethod]
        public void TheTypeListOffersBothSidesOfTheGroupSettlement()
        {
            var (vm, _, _, _, _) = Scene();
            CollectionAssert.AreEqual(
                new[] { "単杭", "群杭", "単杭+群杭", "基礎梁考慮", "基礎梁考慮+群杭",
                        SettlementTypeNames.GroupWithBeam, SettlementTypeNames.SingleGroupWithBeam },
                vm.AnalysisResultSettlementOption.ToArray(), "沈下量の沈下種別");
            CollectionAssert.AreEqual(vm.AnalysisResultSettlementOption.ToArray(), vm.SettlementTypeKeysFor("沈下部材角").ToArray(),
                "沈下部材角は沈下量と同じ種別を選べる");
            CollectionAssert.AreEqual(new[] { "基礎梁考慮", SettlementTypeNames.SingleGroupWithBeam }, vm.SettlementTypeKeysFor("沈下応力").ToArray(),
                "沈下応力で基礎梁ありの解析の梁応力を選べません");
            CollectionAssert.AreEqual(new[] { "単杭", "基礎梁考慮" }, vm.SettlementTypeKeysFor("沈下反力（地盤）").ToArray());

            // 表示内容のキーは種別ごとに違い、どれも部材角として描き分けられる
            vm.AnalysisResultContent = "沈下部材角";
            var contents = new List<string>();
            foreach (var key in vm.AnalysisResultSettlementOption.ToArray())
            {
                vm.AnalysisResultSettlementType = key;
                Assert.IsTrue(SettlementTypeNames.IsMemberAngleContent(vm.EffectiveSettlementContent), key);
                contents.Add(vm.EffectiveSettlementContent);
            }
            Assert.AreEqual(contents.Count, contents.Distinct().Count(), "別の種別が同じ表示内容になっています: " + string.Join(", ", contents));
        }

        /// <summary>
        /// 基礎梁ありの記録ができた・消えたことの知らせ (6 か所) で、一覧が組み直されること。
        /// 以前は解析済みの印だけで組み直しており、基礎梁ありの記録は一覧の材料になっていなかった。
        /// </summary>
        [TestMethod]
        public void TheTypeListFollowsTheBeamAwareRecords()
        {
            var (vm, input, _, beam, _) = Scene();
            input.PileGroupSettlement.CaseRecords.Remove(beam);
            Raise(vm, nameof(MainWindowViewModel.HasGroupSettlementBeamAwareCases));
            CollectionAssert.DoesNotContain(vm.AnalysisResultSettlementOption.ToArray(), SettlementTypeNames.GroupWithBeam,
                "基礎梁ありの記録が無いのに選べます");

            input.PileGroupSettlement.CaseRecords.Add(beam);
            Raise(vm, nameof(MainWindowViewModel.HasGroupSettlementBeamAwareCases));
            CollectionAssert.Contains(vm.AnalysisResultSettlementOption.ToArray(), SettlementTypeNames.SingleGroupWithBeam,
                "基礎梁ありの記録ができたのに選べません");
        }

        [TestMethod]
        public void ChoosingAType_SwitchesTheRibbonRoute_AndSwitchingTheRouteSwitchesTheType()
        {
            var (vm, input, nonBeam, beam, _) = Scene();

            vm.AnalysisResultSettlementType = SettlementTypeNames.GroupWithBeam;
            Assert.AreEqual("基礎梁あり", vm.GroupSettlementRouteSelector, "種別に合わせてリボンの群杭沈下を切り替えていません");
            Assert.AreSame(beam, input.PileGroupSettlement.ActiveRecord, "コンタが描く記録が種別とそろっていません");

            vm.GroupSettlementRouteSelector = "基礎梁なし";
            Assert.AreEqual("群杭", vm.AnalysisResultSettlementType, "リボンで基礎梁なしにしたのに種別が基礎梁ありのままです");
            Assert.AreSame(nonBeam, input.PileGroupSettlement.ActiveRecord);

            vm.GroupSettlementRouteSelector = "基礎梁あり";
            Assert.AreEqual(SettlementTypeNames.GroupWithBeam, vm.AnalysisResultSettlementType);

            vm.AnalysisResultSettlementType = "基礎梁考慮+群杭";
            Assert.AreEqual("基礎梁なし", vm.GroupSettlementRouteSelector);
            vm.GroupSettlementRouteSelector = "基礎梁あり";
            Assert.AreEqual(SettlementTypeNames.SingleGroupWithBeam, vm.AnalysisResultSettlementType,
                "基礎梁を考えた単杭＋群杭の、基礎梁ありの側へ合わせていません");
            vm.GroupSettlementRouteSelector = "基礎梁なし";
            Assert.AreEqual("単杭+群杭", vm.AnalysisResultSettlementType);

            // 群杭沈下を使わない種別はリボンを切り替えてもそのまま
            vm.AnalysisResultSettlementType = "単杭";
            vm.GroupSettlementRouteSelector = "基礎梁あり";
            Assert.AreEqual("単杭", vm.AnalysisResultSettlementType);
        }

        /// <summary>
        /// 種別は名前どおりの記録を描くこと。リボンの「群杭沈下」と食い違っていても (切り替える先の種別が選べないときなど)。
        /// </summary>
        [TestMethod]
        public void EachTypeDrawsTheRecordItIsNamedFor_WhateverTheRibbonShows()
        {
            var (vm, input, nonBeam, beam, _) = Scene();
            ShowRouteWithoutLinking(input, beamAware: true);
            Assert.AreSame(beam, PileSettlementComposition.DisplayedGroupRecord(input), "(前提) リボンは基礎梁ありを表示中");

            Assert.AreSame(nonBeam, vm.GroupRecordForSelectedCase(input, beamAware: false),
                "「群杭（基礎梁なし）」に、表示中の基礎梁ありの記録を使っています");
            Assert.AreSame(beam, vm.GroupRecordForSelectedCase(input, beamAware: true));

            // 基礎梁なしの記録は常時だけ。地震時のケースでは基礎梁なしの群杭沈下は無い (常時の記録で代えない)
            vm.SelectedLoadCaseName = "U1";
            Assert.IsNull(vm.GroupRecordForSelectedCase(input, beamAware: false));
        }

        /// <summary>
        /// 基礎梁の変形と梁応力は、種別が基礎梁ありのときだけ基礎梁ありの記録を描くこと。
        /// 以前はリボンの「群杭沈下」が基礎梁ありなら、「単杭（基礎梁考慮）」の変形・梁応力として基礎梁ありの解析の結果を描いた。
        /// </summary>
        [TestMethod]
        public void TheBeamShapeAndForcesFollowTheType_NotTheRibbon()
        {
            var (vm, input, _, _, vb) = Scene();
            ShowRouteWithoutLinking(input, beamAware: true);

            vm.AnalysisResultSettlementType = "基礎梁考慮";
            Assert.AreSame(vb, vm.GetActiveVerticalBeamCaseResult(),
                "「単杭（基礎梁考慮）」なのに基礎梁ありの解析の結果を描いています");
            vm.AnalysisResultContent = "沈下応力";
            Assert.AreEqual("基礎梁考慮沈下梁応力", vm.EffectiveSettlementContent);

            vm.AnalysisResultSettlementType = SettlementTypeNames.SingleGroupWithBeam;
            Assert.AreEqual(SettlementTypeNames.SingleGroupWithBeamBeamForceContent, vm.EffectiveSettlementContent);
            var synth = vm.GetActiveVerticalBeamCaseResult();
            Assert.IsNotNull(synth);
            Assert.AreEqual(34.0, synth.PileResults.Single().Settlement_mm, 1e-12, "杭頭の沈下は群杭沈下と単杭沈下の和");

            // 基礎梁ありの記録も選んでいる荷重ケースのもの
            vm.SelectedLoadCaseName = "U1";
            Assert.IsNull(vm.GetActiveVerticalBeamCaseResult(), "解いていないケースで別のケースの記録を描いています");
        }

        [TestMethod]
        public void TheGraphDrawsTheBeamAwareGroupPartOnItsOwn()
        {
            var (_, input, _, beam, _) = Scene();
            var line = GraphViewModel.BuildSettlementLine(input, input.PileLayoutItems, "Y", SettlementTypeNames.GraphGroupWithBeam, "VL",
                beam, _ => double.NaN, _ => double.NaN);
            Assert.AreEqual(30.0, line.Ys.Single(), 1e-12, "群杭（基礎梁あり）のグラフは群杭ぶんだけ");
            StringAssert.Contains(line.Label, "基礎梁あり");
        }

        /// <summary>
        /// 基礎梁なしの群杭沈下は常時だけ求めるので、地震時のケースのグラフでは「結果なし」に理由を添えること
        /// (「結果なし」とだけ書くと解析し忘れに読める)。
        /// </summary>
        [TestMethod]
        public void TheGraphSaysWhyThereIsNoNonBeamGroupForASeismicCase()
        {
            var (_, input, _, _, _) = Scene();
            var line = GraphViewModel.BuildSettlementLine(input, input.PileLayoutItems, "Y", "沈下 群杭", "U1",
                null, _ => double.NaN, _ => double.NaN);
            Assert.IsTrue(double.IsNaN(line.Ys.Single()));
            Assert.IsTrue(line.Notes.Any(n => n.Contains("常時 (VL) について求めます")), string.Join(" / ", line.Notes));
        }

        private static void Raise(MainWindowViewModel vm, string propertyName)
        {
            var raise = typeof(CommunityToolkit.Mvvm.ComponentModel.ObservableObject).GetMethod("OnPropertyChanged",
                BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(PropertyChangedEventArgs)], null)!;
            raise.Invoke(vm, [new PropertyChangedEventArgs(propertyName)]);
        }
    }
}
