using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using PileDesign.Common;
using PileDesign.Common.Undo;
using PileDesign.Constants;
using PileDesign.FEM;
using PileDesign.Models.InputData;
using PileDesign.Models.Results;
using PileDesign.Services;
using PileDesign.Views;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using static PileDesign.Views.AutoIsFrontPilesWindow;
using static PileDesign.Views.EditPileLayoutWindow;
using static PileDesign.Views.MoveCopyWindow;
using Point = System.Windows.Point;
using ToolkitRelayCommand = CommunityToolkit.Mvvm.Input.RelayCommand;

using Serilog;

namespace PileDesign.ViewModels
{
    // MainWindowViewModel partial: 解析結果の表示（計算書/グラフ/テーブル/ログ/検定ウィンドウ・結果テーブル構築）
    public partial class MainWindowViewModel
    {
        // 計算書出力ウィンドウ表示メソッド
        [RelayCommand]
        private void OpenDocxOutputWindow()
        {
            try
            {
                // StackOverflow 等のプロセス即死時に到達位置を特定するためのブレッドクラム
                // (File シンクはイベント毎フラッシュなので直前の行までは必ず残る)
                Log.Information("[Docx] 出力設定ウィンドウ: 解析済みフラグ更新開始");

                // 水平解析済みの荷重ケース・荷重組合せ・液状化条件を判定
                UpdateDocxOutputAnalyzedFlags();

                Log.Information("[Docx] 出力設定ウィンドウ: 生成・表示");
                var dockxOutputOptionWindow = new DocxOutputWindow(this)
                {
                    Owner = System.Windows.Application.Current?.MainWindow,
                };
                dockxOutputOptionWindow.ShowDialog();
                Log.Information("[Docx] 出力設定ウィンドウ: クローズ");
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "計算書出力ウィンドウ の表示に失敗", "計算書出力ウィンドウ");
                MessageService.Show(GuardMessages.WindowOpenFailed("計算書出力ウィンドウ"), "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// AnalysisStepResults を参照し、各荷重ケース・荷重組合せ・液状化条件の解析済みフラグを設定。
        ///
        /// ⚠ 注意: IsApplicable には触らない。
        ///   - IsApplicable は「ユーザーが解析対象に含めたい」という入力意図 (CanExecuteAnalysis でも参照)
        ///   - IsAnalyzed は「実際に解析が済んでいるか」の結果状態
        ///   両者を混同して IsApplicable=false に強制すると、未解析時に DocxOutputWindow を開いただけで
        ///   F9 ボタンが永久に押せなくなる。docx 出力でフィルタする場合は IsAnalyzed (もしくは
        ///   解析結果存在チェック) のみで判定する。
        /// </summary>
        private void UpdateDocxOutputAnalyzedFlags()
        {
            var results = CurrentModel?.AnalysisStepResults;
            if (results == null || results.Count == 0)
            {
                // 解析結果なし → すべて IsAnalyzed=false に
                foreach (var lc in CurrentInputModel.LoadCasesInput.LoadCasesLevel1) lc.IsAnalyzed = false;
                foreach (var lc in CurrentInputModel.LoadCasesInput.LoadCasesLevel2) lc.IsAnalyzed = false;
                foreach (var comb in CurrentInputModel.LoadCasesInput.LoadCombinations) comb.IsAnalyzed = false;
                DocxOutput.IsLiquefactionYesAnalyzed = false;
                DocxOutput.IsLiquefactionNoAnalyzed = false;
                DocxOutput.IncludeOutputLiquefactionYes = false;
                DocxOutput.IncludeOutputLiquefactionNo = false;
                return;
            }

            // 解析済みの荷重ケース・組合せは番号で照合する (計算書へ写す CopyReportSelectionFrom と同じ)。
            // 以前は名前で照合していた。組合せの名前は係数の文字列なので、解析後に係数を変えると解析済みの組合せが
            // 「未解析」になって画面では外せないのに計算書には載り、係数が近い 2 つは片方だけ解いても両方「解析済み」になった。
            // 荷重ケースも解析後に名前を変えると同じことが起きた
            var analyzedCases = new HashSet<(int Level, int No)>(
                results.Where(r => r.LoadCase != null).Select(r => (r.LoadCase.Level, r.LoadCase.No)));

            foreach (var lc in CurrentInputModel.LoadCasesInput.LoadCasesLevel1)
                lc.IsAnalyzed = analyzedCases.Contains((lc.Level, lc.No));
            foreach (var lc in CurrentInputModel.LoadCasesInput.LoadCasesLevel2)
                lc.IsAnalyzed = analyzedCases.Contains((lc.Level, lc.No));

            var analyzedCombNos = new HashSet<int>(
                results.Where(r => r.LoadCombination != null).Select(r => r.LoadCombination.No));

            foreach (var comb in CurrentInputModel.LoadCasesInput.LoadCombinations)
                comb.IsAnalyzed = analyzedCombNos.Contains(comb.No);

            // 液状化条件
            DocxOutput.IsLiquefactionYesAnalyzed = results.Any(r => r.IsLiquefaction);
            DocxOutput.IsLiquefactionNoAnalyzed = results.Any(r => !r.IsLiquefaction);
            DocxOutput.IncludeOutputLiquefactionYes = DocxOutput.IsLiquefactionYesAnalyzed;
            DocxOutput.IncludeOutputLiquefactionNo = DocxOutput.IsLiquefactionNoAnalyzed;
        }

        // 解析結果が1つでも存在するか（バインド用プロパティ）
        // 反復解析 (HasGroupSettlementBeamAwareCases) も含めて判定する
        public bool HasAnyAnalysisResult
            => IsHorizontalAnalysisDone || IsVerticalAnalysisDone
               || IsGroupPileSettlementAnalysisDone || IsVerticalBeamAnalysisDone
               || HasGroupSettlementBeamAwareCases;

        /// <summary>
        /// 単杭沈下の荷重-沈下曲線を持っているか (テーブル出力の可否に使う)。
        /// 表は <see cref="BuildSinglePileSettlementTables"/> が組む。
        /// </summary>
        public bool HasSinglePileSettlementCurves =>
            ResultInputModel?.ElementDivision?.SoilPiles?
                .Any(sp => (sp?.LoadDisplacements?.Count ?? 0) > 0) == true;

        // コマンド状態一括更新ヘルパ
        private void RaiseResultCommandsCanExecute()
        {
            if (OpenTableWindowCommand is ToolkitRelayCommand tc) tc.NotifyCanExecuteChanged();
            OpenGraphWindowCommand?.NotifyCanExecuteChanged();
            OpenLogWindowCommand?.NotifyCanExecuteChanged();
        }

        [RelayCommand(CanExecute = nameof(CanOpenGraphWindow))]
        private void OpenGraphWindow()
        {
            try
            {
                if (!HasAnyAnalysisResult) return;

                var viewModel = new GraphViewModel(this)
                {
                    IsHorizontalAnalysisDone = this.IsHorizontalAnalysisDone,
                    IsVerticalAnalysisDone = this.IsVerticalAnalysisDone,
                    IsGroupPileSettlementAnalysisDone = this.IsGroupPileSettlementAnalysisDone
                };
                viewModel.Initialize();

                var graphWindow = new GraphWindow(viewModel);
                graphWindow.Show();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "グラフウィンドウ の表示に失敗", "グラフウィンドウ");
                MessageService.Show(GuardMessages.WindowOpenFailed("グラフウィンドウ"), "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        private bool CanOpenGraphWindow() => HasAnyAnalysisResult;


        // フィールド追加
        private readonly AnalysisResultTableService _tableService = new();

        // プロパティ
        public IReadOnlyList<ResultTable> LatestResultTables { get; private set; } = [];

        // 解析ログ（種別別に保持）
        public ObservableCollection<string> LatestAnalysisLogs { get; private set; } = [];
        public ObservableCollection<string> HorizontalAnalysisLogs { get; private set; } = [];
        public ObservableCollection<string> VerticalBeamAnalysisLogs { get; private set; } = [];

        public void SetLatestAnalysisLogs(IReadOnlyList<string> logs)
        {
            HorizontalAnalysisLogs.Clear();
            foreach (var log in logs)
                HorizontalAnalysisLogs.Add(log);

            // 統合ログも更新
            RebuildLatestAnalysisLogs();
        }

        public void SetVerticalBeamAnalysisLogs(IReadOnlyList<string> logs)
        {
            VerticalBeamAnalysisLogs.Clear();
            foreach (var log in logs)
                VerticalBeamAnalysisLogs.Add(log);

            RebuildLatestAnalysisLogs();
        }

        private void RebuildLatestAnalysisLogs()
        {
            LatestAnalysisLogs.Clear();
            if (HorizontalAnalysisLogs.Count > 0)
            {
                foreach (var log in HorizontalAnalysisLogs)
                    LatestAnalysisLogs.Add(log);
            }
            if (VerticalBeamAnalysisLogs.Count > 0)
            {
                if (LatestAnalysisLogs.Count > 0) LatestAnalysisLogs.Add("");
                LatestAnalysisLogs.Add("=== 単杭沈下解析（基礎梁考慮） ===");
                foreach (var log in VerticalBeamAnalysisLogs)
                    LatestAnalysisLogs.Add(log);
            }
            OnPropertyChanged(nameof(LatestAnalysisLogs));
            OpenLogWindowCommand?.NotifyCanExecuteChanged();
        }

        public ICommand OpenTableWindowCommand { get; private set; }

        private void OpenTableWindow() => OpenTableWindow(pileNoFilter: null);

        /// <summary>
        /// 検定の結果から杭へ移る: 杭番号 (杭配置の PileNo。検定の項目と同じ番号) の杭を選び、平面図でその杭を
        /// 画面の中央に寄せる。選んだ本数を返す (その番号の杭が無ければ 0)。
        /// </summary>
        public int ShowPileOnPlan(int pileNo)
        {
            var piles = CurrentInputModel?.PileLayoutItems?.Where(p => p != null && p.PileNo == pileNo).ToList() ?? [];
            if (piles.Count == 0) return 0;
            int selected = SelectForReview(new PileDesign.Services.ReviewSelection(piles, [], []));
            CenterOnPilesAction?.Invoke(piles);
            return selected;
        }

        /// <summary>
        /// 検定の結果から杭へ移る: 結果のテーブルを、検定の表をその杭の行だけに絞って開く
        /// (支配ケースを含む全条件の検定が、検定比の降順で並ぶ)。
        /// </summary>
        public void OpenEvaluationForPile(int pileNo) => OpenTableWindow(pileNoFilter: pileNo);

        private void OpenTableWindow(int? pileNoFilter)
        {
            try
            {
                var vm = new TableWindowViewModel { MainVm = this };
                vm.AllSeismicLoadCases = CurrentInputModel.LoadCasesInput.AllSeismicLoadCases;
                vm.AnaModel = CurrentModel;

                // 水平解析等の結果テーブルと基礎梁鉛直解析の結果テーブルを統合
                var allTables = new List<ResultTable>(LatestResultTables);
                if (VerticalBeamCaseResults != null)
                {
                    allTables.AddRange(BuildVerticalBeamResultTables());
                }
                // 群杭沈下解析（反復）の結果テーブル
                allTables.AddRange(BuildGroupSettlementBeamAwareTables());
                // 群杭沈下解析（一般）の結果テーブル
                allTables.AddRange(BuildGroupSettlementNonBeamAwareTables());
                // 単杭沈下解析の結果テーブル (荷重-沈下曲線と各杭の沈下量)
                allTables.AddRange(BuildSinglePileSettlementTables());
                // 検定結果 (検定比の降順)
                allTables.AddRange(BuildEvaluationTables());
                vm.LoadTables(allTables);
                vm.PileNoFilter = pileNoFilter;

                var w = new Views.TableWindow { DataContext = vm };
                w.Show();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "テーブルウィンドウ の表示に失敗", "テーブルウィンドウ");
                MessageService.Show(GuardMessages.WindowOpenFailed("テーブルウィンドウ"), "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 検定結果を結果テーブルとして生成する (低減前 / 低減後 の 2 枚)。
        ///
        /// 結果を確認しに来た人が最初に開くのはこのテーブルウィンドウなので、
        /// 検定比もここから見られるようにする
        /// (検定ウィンドウを開いてボタンを押さないと分からない状態だった)。
        ///
        /// 荷重ケース・組合せ・液状化をまたいで 1 枚にまとめる。
        /// 支配ケースを探すには、全条件を検定比の降順で並べたものが要るため。
        /// </summary>
        private List<ResultTable> BuildEvaluationTables()
        {
            var tables = new List<ResultTable>();
            var columns = ResultColumnReflectionCache.GetColumns(typeof(EvaluationItem));

            AddBearingTable(tables, columns);
            AddSettlementEvaluationTable(tables, columns);
            AddSettlementDeformationAngleTable(tables, columns);
            AddFoundationBeamInclinationTable(tables, columns);

            if (CurrentModel == null || !IsHorizontalAnalysisDone) return tables;

            foreach (var (factored, label) in new[] { (false, "低減前"), (true, "低減後") })
            {
                EvaluationResult result;
                try
                {
                    result = EvaluationService.BuildEvaluationResult(this, factored);
                }
                catch (Exception ex)
                {
                    // 検定が組めなくても他の結果テーブルは出す
                    Serilog.Log.Warning(ex, "[検定テーブル] 生成に失敗 ({Label})", label);
                    continue;
                }

                if (result.IsEmpty) continue;

                tables.Add(new ResultTable
                {
                    Name = $"検定結果（{label}水平解析）",
                    Category = "検定",
                    Columns = columns,
                    Rows = result.ByRatioDescending.Cast<object>().ToList(),
                    SpansAllConditions = true,
                });
            }

            return tables;
        }

        /// <summary>
        /// 杭の鉛直支持力の検定を 1 枚の表にする。
        ///
        /// 水平解析の検定 (低減前 / 低減後) とは別の表にしてある。
        /// 支持力は応答値が入力した杭軸力、限界値が地盤と杭体で決まるため
        /// 低減の有無で変わらず、2 枚に載せると同じ行が重複して支配ケースを読み違える。
        /// 同じ理由で水平解析が済んでいなくても (杭要素分割だけで) 出せる。
        /// </summary>
        /// <summary>
        /// 杭の沈下量の検定を 1 枚の表にする。<b>基本設定で有効にしたときだけ出る。</b>
        ///
        /// 支持力と同じく、応答値は沈下解析の結果・限界値は入力した許容沈下量なので
        /// 低減の有無で変わらない。水平解析が済んでいなくても出せる。
        /// </summary>
        private void AddSettlementEvaluationTable(List<ResultTable> tables, ResultColumnDescriptor[] columns)
        {
            try
            {
                var inputModel = ResultInputModel ?? CurrentInputModel;
                var result = new EvaluationResult(PileSettlementEvaluator.Evaluate(inputModel));
                if (result.IsEmpty) return;   // 検定しない設定、または許容値が未入力

                tables.Add(new ResultTable
                {
                    Name = "検定結果（杭の沈下量）",
                    Category = "検定",
                    Columns = columns,
                    Rows = result.ByRatioDescending.Cast<object>().ToList(),
                    SpansAllConditions = true,
                });
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "沈下量の検定テーブルの生成に失敗");
            }
        }

        /// <summary>
        /// 沈下による杭頭変形角 (常時・使用限界) の検定を 1 枚の表にする。沈下解析をしていなければ出ない。
        ///
        /// 以前は水平解析の検定の中にあり、水平解析を済ませないと出ず、低減前・低減後の 2 枚に同じ行が並んでいた。
        /// 沈下の結果だけで決まるので、沈下量の検定と同じく水平解析が済んでいなくても出す。
        /// </summary>
        private void AddSettlementDeformationAngleTable(List<ResultTable> tables, ResultColumnDescriptor[] columns)
        {
            try
            {
                var result = new EvaluationResult(SettlementDeformationAngleEvaluator.Evaluate(ResultInputModel ?? CurrentInputModel));
                if (result.IsEmpty) return;   // 沈下解析をしていない、または杭が 1 本

                tables.Add(new ResultTable
                {
                    Name = "検定結果（沈下による杭頭変形角）",
                    Category = "検定",
                    Columns = columns,
                    Rows = result.ByRatioDescending.Cast<object>().ToList(),
                    SpansAllConditions = true,
                });
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "沈下による杭頭変形角の検定テーブルの生成に失敗");
            }
        }

        /// <summary>
        /// 群杭沈下解析（基礎梁あり）の結果による基礎梁の傾斜角の検定を 1 枚の表にする。記録が無ければ出ない。
        ///
        /// 以前は水平解析の検定の中にあり、水平解析を済ませないと出ず、低減前・低減後の 2 枚に同じ行が並んでいた。
        /// 沈下の結果だけで決まるので、沈下による杭頭変形角と同じく水平解析が済んでいなくても出す。
        /// </summary>
        private void AddFoundationBeamInclinationTable(List<ResultTable> tables, ResultColumnDescriptor[] columns)
        {
            try
            {
                var result = new EvaluationResult(FoundationBeamInclinationEvaluator.Evaluate(ResultInputModel ?? CurrentInputModel));
                if (result.IsEmpty) return;   // 群杭沈下解析（基礎梁あり）をしていない、または基礎梁が無い

                tables.Add(new ResultTable
                {
                    Name = "検定結果（基礎梁の傾斜角）",
                    Category = "検定",
                    Columns = columns,
                    Rows = result.ByRatioDescending.Cast<object>().ToList(),
                    SpansAllConditions = true,
                });
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "基礎梁の傾斜角の検定テーブルの生成に失敗");
            }
        }

        private void AddBearingTable(List<ResultTable> tables, ResultColumnDescriptor[] columns)
        {
            try
            {
                var inputModel = ResultInputModel ?? CurrentInputModel;
                string seismicGrade = inputModel?.FundamentalInput?.SeismicGrade ?? "A";
                var result = new EvaluationResult(PileBearingEvaluator.Evaluate(inputModel, seismicGrade));
                if (result.IsEmpty) return;

                tables.Add(new ResultTable
                {
                    Name = "検定結果（杭の鉛直支持力）",
                    Category = "検定",
                    Columns = columns,
                    Rows = result.ByRatioDescending.Cast<object>().ToList(),
                    SpansAllConditions = true,
                });
            }
            catch (Exception ex)
            {
                // 支持力が組めなくても他の結果テーブルは出す
                Serilog.Log.Warning(ex, "[検定テーブル] 支持力の生成に失敗");
            }
        }

        /// <summary>
        /// 基礎梁鉛直解析結果からResultTableリストを生成する
        /// </summary>
        private List<ResultTable> BuildVerticalBeamResultTables()
        {
            var tables = new List<ResultTable>();
            if (VerticalBeamCaseResults == null) return tables;

            foreach (var caseResult in VerticalBeamCaseResults)
            {
                // 杭結果テーブル
                if (caseResult.PileResults?.Count > 0)
                {
                    var cols = new List<ResultColumnDescriptor>
                    {
                        new() { Header = "杭No", Order = 0, Property = typeof(FEM.VerticalBeamPileResult).GetProperty(nameof(FEM.VerticalBeamPileResult.PileNo))! },
                        new() { Header = "X (m)", Order = 1, Property = typeof(FEM.VerticalBeamPileResult).GetProperty(nameof(FEM.VerticalBeamPileResult.X))!, Format = "N3" },
                        new() { Header = "Y (m)", Order = 2, Property = typeof(FEM.VerticalBeamPileResult).GetProperty(nameof(FEM.VerticalBeamPileResult.Y))!, Format = "N3" },
                        new() { Header = "入力荷重 (kN)", Order = 3, Property = typeof(FEM.VerticalBeamPileResult).GetProperty(nameof(FEM.VerticalBeamPileResult.InputLoad_kN))!, Format = "N1" },
                        new() { Header = "杭反力 (kN)", Order = 4, Property = typeof(FEM.VerticalBeamPileResult).GetProperty(nameof(FEM.VerticalBeamPileResult.Reaction_kN))!, Format = "N1" },
                        new() { Header = "沈下量 (mm)", Order = 5, Property = typeof(FEM.VerticalBeamPileResult).GetProperty(nameof(FEM.VerticalBeamPileResult.Settlement_mm))!, Format = "N2" },
                    };
                    tables.Add(new ResultTable
                    {
                        Name = $"基礎梁考慮 杭結果 ({caseResult.LoadCaseName})",
                        Category = "基礎梁考慮沈下",
                        Columns = cols,
                        Rows = caseResult.PileResults.Cast<object>().ToList(),
                        LoadCaseName = caseResult.LoadCaseName
                    });
                }

                // 節点変位テーブル
                if (caseResult.NodeResults?.Count > 0)
                {
                    var cols = new List<ResultColumnDescriptor>
                    {
                        new() { Header = "節点名", Order = 0, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.NodeName))! },
                        new() { Header = "X (m)", Order = 1, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.X))!, Format = "N3" },
                        new() { Header = "Y (m)", Order = 2, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.Y))!, Format = "N3" },
                        new() { Header = "Z (m)", Order = 3, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.Z))!, Format = "N3" },
                        new() { Header = "Uz (mm)", Order = 4, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.Uz_mm))!, Format = "N3" },
                        new() { Header = "Rx (rad)", Order = 5, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.Rx_rad))!, Format = "F5" },
                        new() { Header = "Ry (rad)", Order = 6, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.Ry_rad))!, Format = "F5" },
                    };
                    tables.Add(new ResultTable
                    {
                        Name = $"基礎梁考慮 節点変位 ({caseResult.LoadCaseName})",
                        Category = "基礎梁考慮沈下",
                        Columns = cols,
                        Rows = caseResult.NodeResults.Cast<object>().ToList(),
                        LoadCaseName = caseResult.LoadCaseName
                    });
                }

                // 梁応力テーブル
                if (caseResult.BeamResults?.Count > 0)
                {
                    var cols = new List<ResultColumnDescriptor>
                    {
                        new() { Header = "梁名", Order = 0, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.BeamName))! },
                        new() { Header = "Ni (kN)", Order = 1, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Ni))!, Format = "N1" },
                        new() { Header = "Qyi (kN)", Order = 2, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Qyi))!, Format = "N1" },
                        new() { Header = "Qzi (kN)", Order = 3, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Qzi))!, Format = "N1" },
                        new() { Header = "Mxi (kNm)", Order = 4, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Mxi))!, Format = "N1" },
                        new() { Header = "Myi (kNm)", Order = 5, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Myi))!, Format = "N1" },
                        new() { Header = "Mzi (kNm)", Order = 6, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Mzi))!, Format = "N1" },
                        new() { Header = "Nj (kN)", Order = 7, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Nj))!, Format = "N1" },
                        new() { Header = "Qyj (kN)", Order = 8, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Qyj))!, Format = "N1" },
                        new() { Header = "Qzj (kN)", Order = 9, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Qzj))!, Format = "N1" },
                        new() { Header = "Mxj (kNm)", Order = 10, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Mxj))!, Format = "N1" },
                        new() { Header = "Myj (kNm)", Order = 11, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Myj))!, Format = "N1" },
                        new() { Header = "Mzj (kNm)", Order = 12, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Mzj))!, Format = "N1" },
                    };
                    tables.Add(new ResultTable
                    {
                        Name = $"基礎梁考慮 梁応力 ({caseResult.LoadCaseName})",
                        Category = "基礎梁考慮沈下",
                        Columns = cols,
                        Rows = caseResult.BeamResults.Cast<object>().ToList(),
                        LoadCaseName = caseResult.LoadCaseName
                    });
                }
            }

            return tables;
        }

        /// <summary>
        /// 群杭沈下解析（反復）(個別矩形（基礎梁考慮）反復) の結果テーブルを生成。
        /// 杭結果 / 節点変位 / 梁応力 / 土層グリッド変位 を全ケース分。
        /// </summary>
        private List<ResultTable> BuildGroupSettlementBeamAwareTables()
        {
            // 出所は解析時のスナップショット (ResultInputModel)。現在の入力を読むと、
            // 解析後に杭を足したり配置を変えたりした状態で結果の行を組むことになる。
            var tables = new List<ResultTable>();
            var pgs = ResultInputModel?.PileGroupSettlement;
            if (pgs?.CaseRecords == null) return tables;

            const string category = "群杭沈下解析（基礎梁あり）";
            const string prefix = "群杭沈下解析（基礎梁あり）";

            foreach (var rec in pgs.CaseRecords.Where(r => r.IsBeamAware))
            {
                string caseName = rec.LoadCaseName ?? "";

                // 杭結果テーブル: PileSettlements_mm / PileReactions_kN / SpringStiffness を統合した行
                if (ResultInputModel.PileLayoutItems != null && rec.PileSettlements_mm.Count > 0)
                {
                    var rows = new List<object>();
                    foreach (var pile in ResultInputModel.PileLayoutItems)
                    {
                        rec.PileReactions_kN.TryGetValue(pile.PileNo, out double r);
                        rec.SpringStiffness.TryGetValue(pile.PileNo, out double k);
                        // 杭頭の沈下は単杭沈下と群杭沈下の和。以前の版の解き方の記録は内訳を持たない (群杭沈下・単杭沈下は空欄)
                        rows.Add(new BeamAwarePileResultRow
                        {
                            PileNo = pile.PileNo,
                            X = pile.Point3D.X,
                            Y = pile.Point3D.Y,
                            Reaction_kN = r,
                            GroupSettlement_mm = rec.IncludesSinglePile ? PileDesign.Services.PileSettlementComposition.GroupOnly_mm(rec, pile.PileNo) : null,
                            SinglePileSettlement_mm = rec.IncludesSinglePile && rec.SinglePileSettlements_mm!.TryGetValue(pile.PileNo, out double ss) ? ss : null,
                            Settlement_mm = rec.PileHeadSettlement_mm(pile.PileNo) ?? 0.0,
                            SpringStiffness_kN_per_m = k,
                        });
                    }
                    tables.Add(new ResultTable
                    {
                        Name = $"{prefix} 杭結果",
                        Category = category,
                        Columns =
                        [
                            new() { Header = "杭No", Order = 0, Property = typeof(BeamAwarePileResultRow).GetProperty(nameof(BeamAwarePileResultRow.PileNo))! },
                            new() { Header = "X (m)", Order = 1, Property = typeof(BeamAwarePileResultRow).GetProperty(nameof(BeamAwarePileResultRow.X))!, Format = "N3" },
                            new() { Header = "Y (m)", Order = 2, Property = typeof(BeamAwarePileResultRow).GetProperty(nameof(BeamAwarePileResultRow.Y))!, Format = "N3" },
                            new() { Header = "基礎反力 (kN)", Order = 3, Property = typeof(BeamAwarePileResultRow).GetProperty(nameof(BeamAwarePileResultRow.Reaction_kN))!, Format = "N1" },
                            new() { Header = "群杭沈下 (mm)", Order = 4, Property = typeof(BeamAwarePileResultRow).GetProperty(nameof(BeamAwarePileResultRow.GroupSettlement_mm))!, Format = "N2" },
                            new() { Header = "単杭沈下 (mm)", Order = 5, Property = typeof(BeamAwarePileResultRow).GetProperty(nameof(BeamAwarePileResultRow.SinglePileSettlement_mm))!, Format = "N2" },
                            new() { Header = "沈下量（合計） (mm)", Order = 6, Property = typeof(BeamAwarePileResultRow).GetProperty(nameof(BeamAwarePileResultRow.Settlement_mm))!, Format = "N2" },
                            new() { Header = "ばね (kN/m)", Order = 7, Property = typeof(BeamAwarePileResultRow).GetProperty(nameof(BeamAwarePileResultRow.SpringStiffness_kN_per_m))!, Format = "E2" },
                        ],
                        Rows = rows,
                        LoadCaseName = caseName,
                    });
                }

                // 節点変位
                if (rec.NodeResults?.Count > 0)
                {
                    tables.Add(new ResultTable
                    {
                        Name = $"{prefix} 節点変位",
                        Category = category,
                        Columns =
                        [
                            new() { Header = "節点名", Order = 0, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.NodeName))! },
                            new() { Header = "X (m)", Order = 1, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.X))!, Format = "N3" },
                            new() { Header = "Y (m)", Order = 2, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.Y))!, Format = "N3" },
                            new() { Header = "Z (m)", Order = 3, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.Z))!, Format = "N3" },
                            new() { Header = "Uz (mm)", Order = 4, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.Uz_mm))!, Format = "N3" },
                            new() { Header = "Rx (rad)", Order = 5, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.Rx_rad))!, Format = "F5" },
                            new() { Header = "Ry (rad)", Order = 6, Property = typeof(FEM.VerticalBeamNodeResult).GetProperty(nameof(FEM.VerticalBeamNodeResult.Ry_rad))!, Format = "F5" },
                        ],
                        Rows = rec.NodeResults.Cast<object>().ToList(),
                        LoadCaseName = caseName,
                    });
                }

                // 梁応力
                if (rec.BeamResults?.Count > 0)
                {
                    tables.Add(new ResultTable
                    {
                        Name = $"{prefix} 梁応力",
                        Category = category,
                        Columns =
                        [
                            new() { Header = "梁名", Order = 0, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.BeamName))! },
                            new() { Header = "Ni (kN)",   Order = 1,  Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Ni))!, Format = "N1" },
                            new() { Header = "Qyi (kN)",  Order = 2,  Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Qyi))!, Format = "N1" },
                            new() { Header = "Qzi (kN)",  Order = 3,  Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Qzi))!, Format = "N1" },
                            new() { Header = "Mxi (kNm)", Order = 4,  Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Mxi))!, Format = "N1" },
                            new() { Header = "Myi (kNm)", Order = 5,  Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Myi))!, Format = "N1" },
                            new() { Header = "Mzi (kNm)", Order = 6,  Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Mzi))!, Format = "N1" },
                            new() { Header = "Nj (kN)",   Order = 7,  Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Nj))!, Format = "N1" },
                            new() { Header = "Qyj (kN)",  Order = 8,  Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Qyj))!, Format = "N1" },
                            new() { Header = "Qzj (kN)",  Order = 9,  Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Qzj))!, Format = "N1" },
                            new() { Header = "Mxj (kNm)", Order = 10, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Mxj))!, Format = "N1" },
                            new() { Header = "Myj (kNm)", Order = 11, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Myj))!, Format = "N1" },
                            new() { Header = "Mzj (kNm)", Order = 12, Property = typeof(FEM.VerticalBeamBeamResult).GetProperty(nameof(FEM.VerticalBeamBeamResult.Mzj))!, Format = "N1" },
                        ],
                        Rows = rec.BeamResults.Cast<object>().ToList(),
                        LoadCaseName = caseName,
                    });
                }

                // 土層グリッド変位 (反復)
                if (rec.SettlementGridData?.Count > 0)
                {
                    tables.Add(BuildSettlementGridTable(
                        $"{prefix} 土層グリッド変位",
                        category, caseName, rec.SettlementGridData));
                }
            }
            return tables;
        }

        /// <summary>
        /// 群杭沈下解析（一般）(個別矩形（基礎梁考慮）以外) の結果テーブルを生成。
        /// 杭結果 / 節点変位 / 土層グリッド変位 を全ケース分。
        /// 一般解析は梁解析を行わないため、節点変位は杭頭沈下のみを示す簡易表となる。
        /// </summary>
        private List<ResultTable> BuildGroupSettlementNonBeamAwareTables()
        {
            var tables = new List<ResultTable>();
            var pgs = ResultInputModel?.PileGroupSettlement;
            if (pgs?.CaseRecords == null) return tables;

            const string category = "群杭沈下解析（基礎梁なし）";
            const string prefix = "群杭沈下解析（基礎梁なし）";

            foreach (var rec in pgs.CaseRecords.Where(r => !r.IsBeamAware))
            {
                string caseName = rec.LoadCaseName ?? "";
                // 旧形式から復元した結果は、計算して得た結果と見分けられるように表の名前に出す
                string title = rec.IsConvergenceUnknown ? $"{prefix}（旧形式から復元・収束状態 {rec.ConvergenceLabel}）" : prefix;

                // 杭結果: 杭ごとの 沈下量 (反力やばねは無いが LinkedPileNo に紐付く矩形荷重 QA を表示)
                if (ResultInputModel.PileLayoutItems != null && rec.PileSettlements_mm.Count > 0)
                {
                    var loadByPile = new Dictionary<int, double>();
                    if (rec.RectLoads != null)
                    {
                        foreach (var rl in rec.RectLoads)
                        {
                            if (rl.LinkedPileNo > 0)
                            {
                                loadByPile.TryGetValue(rl.LinkedPileNo, out double agg);
                                loadByPile[rl.LinkedPileNo] = agg + rl.QA;
                            }
                        }
                    }
                    var rows = new List<object>();
                    foreach (var pile in ResultInputModel.PileLayoutItems)
                    {
                        rec.PileSettlements_mm.TryGetValue(pile.PileNo, out double s);
                        loadByPile.TryGetValue(pile.PileNo, out double load);
                        rows.Add(new NonBeamAwarePileResultRow
                        {
                            PileNo = pile.PileNo,
                            X = pile.Point3D.X,
                            Y = pile.Point3D.Y,
                            Load_kN = load,
                            Settlement_mm = s,
                        });
                    }
                    tables.Add(new ResultTable
                    {
                        Name = $"{title} 杭結果",
                        Category = category,
                        Columns =
                        [
                            new() { Header = "杭No", Order = 0, Property = typeof(NonBeamAwarePileResultRow).GetProperty(nameof(NonBeamAwarePileResultRow.PileNo))! },
                            new() { Header = "X (m)", Order = 1, Property = typeof(NonBeamAwarePileResultRow).GetProperty(nameof(NonBeamAwarePileResultRow.X))!, Format = "N3" },
                            new() { Header = "Y (m)", Order = 2, Property = typeof(NonBeamAwarePileResultRow).GetProperty(nameof(NonBeamAwarePileResultRow.Y))!, Format = "N3" },
                            new() { Header = "荷重 (kN)", Order = 3, Property = typeof(NonBeamAwarePileResultRow).GetProperty(nameof(NonBeamAwarePileResultRow.Load_kN))!, Format = "N1" },
                            new() { Header = "沈下量 (mm)", Order = 4, Property = typeof(NonBeamAwarePileResultRow).GetProperty(nameof(NonBeamAwarePileResultRow.Settlement_mm))!, Format = "N2" },
                        ],
                        Rows = rows,
                        LoadCaseName = caseName,
                    });

                    // 節点変位 (一般): 梁解析を行わないため、杭頭位置 (= 節点) と Uz のみ。
                    var nodeRows = new List<object>();
                    foreach (var pile in ResultInputModel.PileLayoutItems)
                    {
                        rec.PileSettlements_mm.TryGetValue(pile.PileNo, out double s);
                        nodeRows.Add(new NonBeamAwareNodeRow
                        {
                            NodeName = $"Pile-{pile.PileNo}",
                            X = pile.Point3D.X,
                            Y = pile.Point3D.Y,
                            Z = pile.Point3D.Z,
                            Uz_mm = s,
                        });
                    }
                    tables.Add(new ResultTable
                    {
                        Name = $"{title} 節点変位",
                        Category = category,
                        Columns =
                        [
                            new() { Header = "節点名", Order = 0, Property = typeof(NonBeamAwareNodeRow).GetProperty(nameof(NonBeamAwareNodeRow.NodeName))! },
                            new() { Header = "X (m)", Order = 1, Property = typeof(NonBeamAwareNodeRow).GetProperty(nameof(NonBeamAwareNodeRow.X))!, Format = "N3" },
                            new() { Header = "Y (m)", Order = 2, Property = typeof(NonBeamAwareNodeRow).GetProperty(nameof(NonBeamAwareNodeRow.Y))!, Format = "N3" },
                            new() { Header = "Z (m)", Order = 3, Property = typeof(NonBeamAwareNodeRow).GetProperty(nameof(NonBeamAwareNodeRow.Z))!, Format = "N3" },
                            new() { Header = "Uz (mm)", Order = 4, Property = typeof(NonBeamAwareNodeRow).GetProperty(nameof(NonBeamAwareNodeRow.Uz_mm))!, Format = "N3" },
                        ],
                        Rows = nodeRows,
                        LoadCaseName = caseName,
                    });
                }

                // 土層グリッド変位 (一般)
                if (rec.SettlementGridData?.Count > 0)
                {
                    tables.Add(BuildSettlementGridTable(
                        $"{title} 土層グリッド変位",
                        category, caseName, rec.SettlementGridData));
                }
            }
            return tables;
        }

        /// <summary>
        /// テーブル出力用の行 (単杭沈下解析: 荷重-沈下曲線の 1 段階)。
        ///
        /// 列の並びと呼び名は、単杭沈下解析ウィンドウの表 (<c>SettlementWindow.xaml</c>) に合わせる。
        /// 同じプロパティを同じ画面の中で違う呼び名で出すと、別の量だと読まれる。
        /// </summary>
        public class SinglePileSettlementCurveRow
        {
            public int Step { get; set; }
            /// <summary><c>PileTopLoad</c> — 杭頭荷重。</summary>
            public double PileTopLoad_kN { get; set; }
            /// <summary><c>RzToe</c> — 杭先端支持力。</summary>
            public double ToeResistance_kN { get; set; }
            /// <summary><c>RzCircum</c> — 杭周面抵抗力。</summary>
            public double CircumResistance_kN { get; set; }
            /// <summary><c>Weight</c> — 杭自重。釣り合いを読むのに要る。</summary>
            public double PileWeight_kN { get; set; }
            /// <summary><c>DD0s</c> — 杭頭変位 (初期状態からの増分)。</summary>
            public double HeadDisplacement_mm { get; set; }
            /// <summary><c>DDns</c> — 杭先端変位 (初期状態からの増分)。</summary>
            public double ToeDisplacement_mm { get; set; }
            public string Note { get; set; } = "";
        }

        /// <summary>テーブル出力用の行 (単杭沈下解析: 各杭の沈下量)。</summary>
        public class SinglePileSettlementPileRow
        {
            public int PileNo { get; set; }
            public double X { get; set; }
            public double Y { get; set; }
            public string LoadCaseName { get; set; } = "";
            public double AxialForce_kN { get; set; }
            /// <summary>沈下量 [mm]。結果が無い・求められなかったときは null (空欄。理由は備考)。</summary>
            public double? Settlement_mm { get; set; }
            /// <summary>荷重-沈下曲線の範囲外の軸力なら、その旨 (沈下量は曲線の端の値 = 下限)。結果が無い・求められなかった理由も書く。</summary>
            public string Note { get; set; } = "";
        }

        /// <summary>曲線の範囲外で求めた沈下量の備考。</summary>
        internal const string BeyondCurveNote = "曲線の範囲外 (端の値 = 下限)";

        /// <summary>この杭の土層-杭セットに単杭沈下の結果 (荷重-沈下曲線) が無いときの備考。</summary>
        internal const string NoSingleSettlementNote = "単杭沈下の結果なし (この杭の土層-杭セットを解析していません)";

        /// <summary>軸力から沈下量を求められなかったときの備考 (軸力が数でないなど)。</summary>
        internal const string UnresolvedSettlementNote = "沈下量を求められませんでした (単杭沈下解析をやり直してください)";

        /// <summary>沈下量 [m] を表の値 [mm] に (数でなければ null)。</summary>
        private static double? SettlementCell_mm(double settlement_m) => double.IsFinite(settlement_m) ? settlement_m * 1000.0 : null;

        /// <summary>沈下量の行の備考。数でなければ求められなかったこと、範囲外なら下限であること。</summary>
        private static string SettlementNote(double settlement_m, bool beyondCurve)
            => !double.IsFinite(settlement_m) ? UnresolvedSettlementNote : beyondCurve ? BeyondCurveNote : "";

        /// <summary>
        /// 単杭沈下解析の結果テーブル。
        ///
        /// <para>これまで単杭沈下の結果はグラフ (荷重沈下曲線) だけで、テーブルには 1 枚も
        /// 出していなかった。数値で確かめる手段が無く、単杭沈下しか実行していないと
        /// 「テーブル出力」自体が押せなかった (2026-09-20 に追加)。</para>
        ///
        /// <para>2 種類出す。
        /// <list type="bullet">
        /// <item>土層-杭セットごとの<b>荷重-沈下曲線</b> (グラフと同じ値。杭頭変位・杭先端変位は
        ///   初期状態からの増分 <c>DD0s</c> / <c>DDns</c> で、グラフの縦横に対応する)。
        ///   列の並びと呼び名は単杭沈下解析ウィンドウの表に合わせる</item>
        /// <item><b>各杭の沈下量</b> (荷重ケースごと。3D 表示の数字と同じ値)</item>
        /// </list>
        /// どちらも結果表示と同じ入力 (<see cref="ResultInputModel"/>) から読む。</para>
        /// </summary>
        internal List<ResultTable> BuildSinglePileSettlementTables()
        {
            var tables = new List<ResultTable>();
            const string category = "単杭沈下解析";

            var soilPiles = ResultInputModel?.ElementDivision?.SoilPiles;
            if (soilPiles == null) return tables;

            // ── 荷重-沈下曲線 (土層-杭セットごと) ──
            for (int i = 0; i < soilPiles.Count; i++)
            {
                var sp = soilPiles[i];
                if ((sp?.LoadDisplacements?.Count ?? 0) == 0) continue;

                var sorted = sp!.LoadDisplacements.OrderBy(ld => ld.PileTopLoad).ToList();
                var rows = new List<object>();
                for (int k = 0; k < sorted.Count; k++)
                {
                    var ld = sorted[k];
                    rows.Add(new SinglePileSettlementCurveRow
                    {
                        Step = k + 1,
                        PileTopLoad_kN = ld.PileTopLoad,
                        ToeResistance_kN = ld.RzToe,
                        CircumResistance_kN = ld.RzCircum,
                        PileWeight_kN = ld.Weight,
                        HeadDisplacement_mm = ld.DD0s,
                        ToeDisplacement_mm = ld.DDns,
                        Note = ld.Note ?? "",
                    });
                }

                tables.Add(new ResultTable
                {
                    Name = $"単杭沈下解析 荷重-沈下曲線 (杭セット{i + 1}: 地盤{sp.GroundNo}/杭体{sp.PileBodyNo})",
                    Category = category,
                    SpansAllConditions = true,   // 荷重ケースに紐づかない (曲線そのもの)
                    Columns =
                    [
                        new() { Header = "段階", Order = 0, Property = typeof(SinglePileSettlementCurveRow).GetProperty(nameof(SinglePileSettlementCurveRow.Step))! },
                        new() { Header = "杭頭荷重 (kN)", Order = 1, Property = typeof(SinglePileSettlementCurveRow).GetProperty(nameof(SinglePileSettlementCurveRow.PileTopLoad_kN))!, Format = "N1" },
                        new() { Header = "杭先端支持力 (kN)", Order = 2, Property = typeof(SinglePileSettlementCurveRow).GetProperty(nameof(SinglePileSettlementCurveRow.ToeResistance_kN))!, Format = "N1" },
                        new() { Header = "杭周面抵抗力 (kN)", Order = 3, Property = typeof(SinglePileSettlementCurveRow).GetProperty(nameof(SinglePileSettlementCurveRow.CircumResistance_kN))!, Format = "N1" },
                        new() { Header = "杭自重 (kN)", Order = 4, Property = typeof(SinglePileSettlementCurveRow).GetProperty(nameof(SinglePileSettlementCurveRow.PileWeight_kN))!, Format = "N1" },
                        new() { Header = "杭頭変位 (mm)", Order = 5, Property = typeof(SinglePileSettlementCurveRow).GetProperty(nameof(SinglePileSettlementCurveRow.HeadDisplacement_mm))!, Format = "N3" },
                        new() { Header = "杭先端変位 (mm)", Order = 6, Property = typeof(SinglePileSettlementCurveRow).GetProperty(nameof(SinglePileSettlementCurveRow.ToeDisplacement_mm))!, Format = "N3" },
                        new() { Header = "備考", Order = 7, Property = typeof(SinglePileSettlementCurveRow).GetProperty(nameof(SinglePileSettlementCurveRow.Note))! },
                    ],
                    Rows = rows,
                });
            }

            // ── 各杭の沈下量 (荷重ケースごと) ──
            var piles = ResultInputModel?.PileLayoutItems;
            var loadCases = ResultInputModel?.LoadCasesInput;
            if (piles != null && piles.Count > 0 && tables.Count > 0)
            {
                var pileRows = new List<object>();
                foreach (var pile in piles)
                {
                    if (pile == null) continue;

                    // この杭の土層-杭セットに結果が無ければ、杭が持つ値 (初期値 0) を出さずに「結果なし」の 1 行だけ。
                    // 以前はどれかのセットに結果があれば全杭の行を作り、未計算の杭を 0 mm と出していた (2026-11-04 外部レビュー)
                    if (!Services.SettlementDeformationAngleEvaluator.HasSinglePileSettlement(ResultInputModel!, pile))
                    {
                        pileRows.Add(new SinglePileSettlementPileRow
                        {
                            PileNo = pile.PileNo,
                            X = pile.Point3D.X,
                            Y = pile.Point3D.Y,
                            LoadCaseName = "VL",
                            AxialForce_kN = pile.AxialForceVL0 + pile.AxialForceVLAdditional,
                            Settlement_mm = null,
                            Note = NoSingleSettlementNote,
                        });
                        continue;
                    }

                    pileRows.Add(new SinglePileSettlementPileRow
                    {
                        PileNo = pile.PileNo,
                        X = pile.Point3D.X,
                        Y = pile.Point3D.Y,
                        LoadCaseName = "VL",
                        AxialForce_kN = pile.AxialForceVL0 + pile.AxialForceVLAdditional,
                        Settlement_mm = SettlementCell_mm(pile.SinglePileSettlementVL),   // m → mm
                        Note = SettlementNote(pile.SinglePileSettlementVL, pile.SinglePileSettlementVLBeyondCurve),
                    });

                    if (Models.InputData.SeismicAxialForces.IsSeparated(ResultInputModel))
                    {
                        // 地震時軸力の分離入力: ケース × 組合せごとの行 (βU・βL の同じ組合せは 1 行)
                        AddSeparatedRows(pileRows, pile, 1, loadCases?.LoadCasesLevel1);
                        AddSeparatedRows(pileRows, pile, 2, loadCases?.LoadCasesLevel2);
                    }
                    else
                    {
                        AddLevelRows(pileRows, pile, loadCases?.LoadCasesLevel1,
                            pile.SinglePileSettlementLevel1s, pile.AxialForceLevel1s, pile.SinglePileSettlementLevel1sBeyondCurve);
                        AddLevelRows(pileRows, pile, loadCases?.LoadCasesLevel2,
                            pile.SinglePileSettlementLevel2s, pile.AxialForceLevel2s, pile.SinglePileSettlementLevel2sBeyondCurve);
                    }
                }

                tables.Add(new ResultTable
                {
                    Name = "単杭沈下解析 各杭の沈下量",
                    Category = category,
                    SpansAllConditions = true,   // 荷重ケースを列で区別する
                    Columns =
                    [
                        new() { Header = "杭No", Order = 0, Property = typeof(SinglePileSettlementPileRow).GetProperty(nameof(SinglePileSettlementPileRow.PileNo))! },
                        new() { Header = "X (m)", Order = 1, Property = typeof(SinglePileSettlementPileRow).GetProperty(nameof(SinglePileSettlementPileRow.X))!, Format = "N3" },
                        new() { Header = "Y (m)", Order = 2, Property = typeof(SinglePileSettlementPileRow).GetProperty(nameof(SinglePileSettlementPileRow.Y))!, Format = "N3" },
                        new() { Header = "荷重ケース", Order = 3, Property = typeof(SinglePileSettlementPileRow).GetProperty(nameof(SinglePileSettlementPileRow.LoadCaseName))! },
                        new() { Header = "軸力 (kN)", Order = 4, Property = typeof(SinglePileSettlementPileRow).GetProperty(nameof(SinglePileSettlementPileRow.AxialForce_kN))!, Format = "N1" },
                        new() { Header = "沈下量 (mm)", Order = 5, Property = typeof(SinglePileSettlementPileRow).GetProperty(nameof(SinglePileSettlementPileRow.Settlement_mm))!, Format = "N3" },
                        new() { Header = "備考", Order = 6, Property = typeof(SinglePileSettlementPileRow).GetProperty(nameof(SinglePileSettlementPileRow.Note))!,
                                Tooltip = "軸力が荷重-沈下曲線の範囲を超えているとき、沈下量は曲線の端の値で、実際の沈下の下限です" },
                    ],
                    Rows = pileRows,
                });
            }

            return tables;
        }

        /// <summary>
        /// 各杭の沈下量の行を、レベル別の荷重ケース 1 組ぶん足す。
        /// 沈下量・軸力は荷重ケースと<b>同じ並び</b>で持たれている (グラフ側も同じ対応で読む)。
        /// 並びが足りないときは足さない (解析前・ケース追加後などで長さが揃わないことがある)。
        /// </summary>
        /// <summary>地震時軸力の分離入力のときの、単杭沈下のケース × 組合せごとの行。</summary>
        private static void AddSeparatedRows(List<object> rows, Models.InputData.PileLayoutDataItem pile, int level,
            System.Collections.Generic.IList<Models.InputData.LoadCase>? cases)
        {
            if (cases == null || pile.SinglePileSettlementsSeparated == null) return;
            foreach (var r in pile.SinglePileSettlementsSeparated.Where(r => r.Level == level).OrderBy(r => r.CaseNo).ThenBy(r => r.CombinationNo))
            {
                if (r.CaseNo < 1 || r.CaseNo > cases.Count) continue;
                rows.Add(new SinglePileSettlementPileRow
                {
                    PileNo = pile.PileNo,
                    X = pile.Point3D.X,
                    Y = pile.Point3D.Y,
                    LoadCaseName = (cases[r.CaseNo - 1]?.LoadName ?? "") + Models.InputData.SeismicAxialForces.CombinationSuffix(r.CombinationNo, r.BetaU, r.BetaL),
                    AxialForce_kN = r.AxialLoad,
                    Settlement_mm = SettlementCell_mm(r.Settlement),   // m → mm
                    Note = SettlementNote(r.Settlement, r.BeyondCurve),
                });
            }
        }

        private static void AddLevelRows(
            List<object> rows, Models.InputData.PileLayoutDataItem pile,
            System.Collections.Generic.IList<Models.InputData.LoadCase>? cases,
            System.Collections.Generic.IList<double>? settlements_m,
            System.Collections.Generic.IList<double>? axialForces_kN,
            System.Collections.Generic.IList<bool>? beyondCurve = null)
        {
            if (cases == null || settlements_m == null) return;

            for (int i = 0; i < cases.Count; i++)
            {
                if (i >= settlements_m.Count) break;
                rows.Add(new SinglePileSettlementPileRow
                {
                    PileNo = pile.PileNo,
                    X = pile.Point3D.X,
                    Y = pile.Point3D.Y,
                    LoadCaseName = cases[i]?.LoadName ?? "",
                    AxialForce_kN = (axialForces_kN != null && i < axialForces_kN.Count) ? axialForces_kN[i] : 0.0,
                    Settlement_mm = SettlementCell_mm(settlements_m[i]),   // m → mm
                    Note = SettlementNote(settlements_m[i], Models.InputData.PileLayoutDataItem.BeyondAt(beyondCurve, i)),
                });
            }
        }

        /// <summary>
        /// 土層グリッド変位テーブルを共通で構築 (X, Y, 沈下量 mm)。
        /// </summary>
        private static ResultTable BuildSettlementGridTable(
            string name, string category, string caseName,
            System.Collections.Generic.IEnumerable<Models.InputData.SettlementGridDataItem> grid)
        {
            return new ResultTable
            {
                Name = name,
                Category = category,
                Columns =
                [
                    new() { Header = "X (m)", Order = 0, Property = typeof(Models.InputData.SettlementGridDataItem).GetProperty(nameof(Models.InputData.SettlementGridDataItem.X))!, Format = "N3" },
                    new() { Header = "Y (m)", Order = 1, Property = typeof(Models.InputData.SettlementGridDataItem).GetProperty(nameof(Models.InputData.SettlementGridDataItem.Y))!, Format = "N3" },
                    new() { Header = "沈下量 (mm)", Order = 2, Property = typeof(Models.InputData.SettlementGridDataItem).GetProperty(nameof(Models.InputData.SettlementGridDataItem.Settlement))!, Format = "N3" },
                ],
                Rows = grid.Cast<object>().ToList(),
                LoadCaseName = caseName,
            };
        }

        /// <summary>テーブル出力用の杭結果行 (群杭沈下解析（反復）)。</summary>
        public class BeamAwarePileResultRow
        {
            public int PileNo { get; set; }
            public double X { get; set; }
            public double Y { get; set; }
            public double Reaction_kN { get; set; }

            /// <summary>群杭沈下 [mm] (再配分後の荷重で)。以前の版の解き方の記録は内訳が無いので null。</summary>
            public double? GroupSettlement_mm { get; set; }

            /// <summary>単杭沈下 [mm] (再配分後の杭頭荷重で)。以前の版の解き方の記録は null。</summary>
            public double? SinglePileSettlement_mm { get; set; }

            /// <summary>杭頭の沈下 [mm] (単杭沈下と群杭沈下の和。以前の版の記録は群杭沈下だけのばねで解いた杭頭の沈下)。</summary>
            public double Settlement_mm { get; set; }
            public double SpringStiffness_kN_per_m { get; set; }
        }

        /// <summary>テーブル出力用の杭結果行 (群杭沈下解析（一般）)。</summary>
        public class NonBeamAwarePileResultRow
        {
            public int PileNo { get; set; }
            public double X { get; set; }
            public double Y { get; set; }
            public double Load_kN { get; set; }
            public double Settlement_mm { get; set; }
        }

        /// <summary>テーブル出力用の節点行 (群杭沈下解析（一般）: 杭頭のみ Uz)。</summary>
        public class NonBeamAwareNodeRow
        {
            public string NodeName { get; set; } = "";
            public double X { get; set; }
            public double Y { get; set; }
            public double Z { get; set; }
            public double Uz_mm { get; set; }
        }

        // ケースタグ抽出正規表現 (例: [L2-1.C1.Liq], [L1-2.C3.NoLq])
        // HorizontalCalculationWindow.xaml.cs の CaseTagPattern と同等。
        private static readonly System.Text.RegularExpressions.Regex CaseTagPattern =
            new(@"\[L\d+-\d+\.C\d+\.(?:Liq|NoLq)\]", System.Text.RegularExpressions.RegexOptions.Compiled);

        [RelayCommand(CanExecute = nameof(CanOpenLogWindow))]
        private void OpenLogWindow()
        {
            if (!CanOpenLogWindow()) return;

            // ログ種別リストを構築。複数ケース解析時はケース別フィルタ済ビューも追加する。
            var logSources = new Dictionary<string, IEnumerable<string>>();
            if (HorizontalAnalysisLogs.Count > 0)
            {
                logSources["水平解析 (全体)"] = HorizontalAnalysisLogs;

                // ログ内のユニークなケースタグを抽出して、ケース別カテゴリを追加
                var caseTags = HorizontalAnalysisLogs
                    .Select(line => CaseTagPattern.Match(line))
                    .Where(m => m.Success)
                    .Select(m => m.Value)
                    .Distinct()
                    .OrderBy(t => t, System.StringComparer.Ordinal)
                    .ToList();

                foreach (var tag in caseTags)
                {
                    // 該当ケースタグを含む行のみ抽出 (open 時点のスナップショット)
                    var filtered = HorizontalAnalysisLogs
                        .Where(line => line.Contains(tag))
                        .ToList();
                    logSources[$"水平解析 {tag}"] = filtered;
                }
            }
            if (VerticalBeamAnalysisLogs.Count > 0)
                logSources["単杭沈下解析（基礎梁考慮）"] = VerticalBeamAnalysisLogs;

            // 個別矩形（基礎梁考慮）反復解析の永続化ログ
            var pgs = ResultInputModel?.PileGroupSettlement;
            if (pgs?.CaseRecords != null)
            {
                foreach (var rec in pgs.CaseRecords.Where(r => r.IsBeamAware && r.IterationLog?.Count > 0))
                {
                    logSources[$"群杭沈下解析（基礎梁あり） [{rec.LoadCaseName}]"] = rec.IterationLog;
                }
            }

            var vm = new LogWindowViewModel(logSources);
            var w = new Views.LogWindow { DataContext = vm };
            w.Show();
        }

        private bool CanOpenLogWindow()
        {
            if (HorizontalAnalysisLogs.Count > 0) return true;
            if (VerticalBeamAnalysisLogs.Count > 0) return true;
            var pgs = ResultInputModel?.PileGroupSettlement;
            if (pgs?.CaseRecords?.Any(r => r.IsBeamAware && r.IterationLog?.Count > 0) == true) return true;
            return false;
        }

        // 解析結果テーブル再生成
        public void RefreshResultTablesFromLastStep()
        {
            // AnaModel または AnalysisStepResults が null/空の場合は早期リターン
            if (CurrentModel == null ||
                CurrentModel.AnalysisStepResults == null ||
                CurrentModel.AnalysisStepResults.Count == 0 ||
                !HasAnyAnalysisResult)
            {
                LatestResultTables = [];
                OnPropertyChanged(nameof(LatestResultTables));
                if (OpenTableWindowCommand is ToolkitRelayCommand tc) tc.NotifyCanExecuteChanged();
                return;
            }

            // デバッグ: AnalysisStepResultsの内容を確認
            foreach (var r in CurrentModel.AnalysisStepResults)
            {
            }

            // 全ての解析結果から一意の組合せ（LoadCase, LoadCombination, IsLiquefaction）を取得
            // 各組合せについて最終ステップのテーブルを生成
            var allTables = new List<ResultTable>();

            var uniqueCombinations = CurrentModel.AnalysisStepResults
                .GroupBy(r => new
                {
                    LoadCaseName = r.LoadCase?.LoadName ?? "",
                    LoadCombinationName = r.LoadCombination?.Name ?? "",
                    r.IsLiquefaction
                })
                .Select(g => g.OrderByDescending(r => r.Step).First()) // 各組合せの最終ステップを取得
                .ToList();

            foreach (var c in uniqueCombinations)
            {
            }

            foreach (var stepResult in uniqueCombinations)
            {
                var tables = _tableService.BuildTables(
                    CurrentModel,
                    stepResult.LoadCase,
                    stepResult.LoadCombination,
                    stepResult.IsLiquefaction,
                    stepResult.Step,
                    CurrentInputModel);

                allTables.AddRange(tables);
            }

            foreach (var t in allTables)
            {
            }

            LatestResultTables = allTables;

            OnPropertyChanged(nameof(LatestResultTables));
            RaiseResultCommandsCanExecute();
        }

    }
}
