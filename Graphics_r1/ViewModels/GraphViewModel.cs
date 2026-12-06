using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PileDesign.Common;
using PileDesign.Common.Undo;
using PileDesign.FEM;
using PileDesign.Models.InputData;
using PileDesign.Models.Results;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlot.WPF;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Serilog;
using PileDesign.Services;
//using System.Windows.Forms;

namespace PileDesign.ViewModels
{
    public partial class GraphViewModel : ObservableObject
    {

        private readonly MainWindowViewModel _mainWindowViewModel;

        /// <summary>メイン画面の VM (結果が古いことを知らせる帯が読む)。</summary>
        public MainWindowViewModel MainVm => _mainWindowViewModel;

        /// <summary>
        /// グラフが基準にする入力。
        ///
        /// 既定は「解析を実行した時点の入力」。現在の入力を混ぜると、
        /// 変位は解析時・断面は編集後という読み手が区別できない図になるため。
        /// 断面性状グラフ (N-M 相関・M-φ・M-θ) に限り「現在の入力」へ切替できる。
        /// その場合、重ねられなくなる解析結果の点は描かない
        /// (<see cref="ShowAnalysisOverlay"/> が false になる)。
        /// </summary>
        public InputModel InputModel => UseCurrentInputForCurves
            ? _mainWindowViewModel.CurrentInputModel
            : _mainWindowViewModel.ResultInputModel;

        private bool _useCurrentInputForCurves;

        /// <summary>断面性状グラフを「現在の入力」で描くか（既定 false = 解析時の入力）。</summary>
        public bool UseCurrentInputForCurves
        {
            get => _useCurrentInputForCurves;
            set
            {
                if (SetProperty(ref _useCurrentInputForCurves, value))
                {
                    OnPropertyChanged(nameof(ShowAnalysisOverlay));
                    OnPropertyChanged(nameof(GraphBasisNoteText));
                    UpdateGraph();
                }
            }
        }

        /// <summary>
        /// 断面性状グラフに解析結果を重ねてよいか。
        /// 「現在の入力」基準では、曲線と結果の点で断面が食い違うので重ねない。
        /// </summary>
        public bool ShowAnalysisOverlay => !UseCurrentInputForCurves;

        /// <summary>「現在の入力」基準のときにグラフへ添える注記。</summary>
        public string GraphBasisNoteText => UseCurrentInputForCurves
            ? "現在の入力の断面（解析結果は非表示）"
            : string.Empty;

        private bool _isGraphBasisOptionVisible;

        /// <summary>基準の切替 UI を出すか（断面性状グラフ かつ 解析結果を保持しているときのみ）。</summary>
        public bool IsGraphBasisOptionVisible
        {
            get => _isGraphBasisOptionVisible;
            set => SetProperty(ref _isGraphBasisOptionVisible, value);
        }

        /// <summary>
        /// 断面性状グラフ（曲線が入力の断面から決まり、解析結果を重ねて描くもの）か。
        ///
        /// 杭頭 M-θ 系は対象外。曲線が「解析時に杭頭ばねへ設定された構成」そのもので、
        /// 現在の入力から作り直す経路が無いため（断面から引き直すには別途 M-θ の再計算が要る）。
        /// </summary>
        private static bool IsSectionPropertyGraph(string? option) =>
            option != null &&
            (option.StartsWith("NMINT") || option.StartsWith("QNINT") || option == "定着部NMINT"
             || option == "杭体M-φ" || option == "杭体EI-φ");

        public bool IsHorizontalAnalysisDone { get; set; }
        public bool IsVerticalAnalysisDone { get; set; }
        public bool IsGroupPileSettlementAnalysisDone { get; set; }
        public bool IsVerticalBeamAnalysisDone { get; set; }

        private string _graphErrorMessage;
        public string GraphErrorMessage
        {
            get => _graphErrorMessage;
            set => SetProperty(ref _graphErrorMessage, value);
        }

        // 情報メッセージ (エラーではないが、ユーザーに伝えたい説明文。
        // 例: 剛結杭で M-θ 描画なし、解析未実行ケース など)
        private string _graphInfoMessage;
        public string GraphInfoMessage
        {
            get => _graphInfoMessage;
            set => SetProperty(ref _graphInfoMessage, value);
        }

        // RequestCloseイベントの実装
        public event EventHandler RequestClose;

        // MainWindowViewModelからAnaModelを取得
        public AnaModel AnaModel => _mainWindowViewModel?.CurrentModel;

        /// <summary>
        /// 杭が解析の要素 (Beams) とつながっているか。つながっていなければ描かずに記録する。
        ///
        /// <para>解析結果があるのに杭の要素が空なのは、グラフが見る入力 (<see cref="InputModel"/>) と解析結果
        /// (<see cref="AnaModel"/>) が 1 組になっていないとき。以前は杭の先頭の要素 (Beams[0]) を確かめずに読み、
        /// 範囲外の例外でグラフが止まった (2026-11-04 に杭応力の深さ分布で実際に)。そのときの原因は、水平解析を
        /// やり直さずに解析結果の控えを取り直すとつながりが空になること (沈下解析の保存など。AnalysisResultSet.Capture で
        /// 直した)。ほかの道で崩れても止まらないよう、ここでも確かめ、そのときの状態をログに残す。</para>
        /// </summary>
        private bool HasAnalysisElements(PileLayoutDataItem pile)
        {
            if (pile?.Beams is { Count: > 0 }) return true;
            var main = _mainWindowViewModel;
            Serilog.Log.Warning(
                "[グラフ] 杭 No.{PileNo} は解析の要素とつながっていないので描きません "
                + "(見ている入力: {Basis}、解析結果の組: {HasSet}、控えの失敗: {SnapshotFailed}、解析後の編集: {Edited})",
                pile?.No,
                ReferenceEquals(InputModel, main?.CurrentInputModel) ? "編集中の入力" : "解析時の控え",
                main?.HasAnalysisResultSet, main?.ResultSnapshotFailed, main?.InputChangedSinceAnalysis);
            return false;
        }

        public ObservableCollection<string> GraphOptions { get; } = [];

        private string _selectedGraphOption;
        public string SelectedGraphOption
        {
            get => _selectedGraphOption;
            set
            {
                if (SetProperty(ref _selectedGraphOption, value))
                {
                    // 基準の切替は断面性状グラフ かつ 解析結果を保持しているときだけ意味がある。
                    // 対象外のグラフへ移ったら「解析時の入力」へ戻す
                    // (結果グラフを現在の入力で描くと混在表示になるため)。
                    bool basisApplies = IsSectionPropertyGraph(value)
                                        && _mainWindowViewModel?.HasAnalysisResultSet == true;
                    IsGraphBasisOptionVisible = basisApplies;
                    if (!basisApplies && UseCurrentInputForCurves)
                    {
                        _useCurrentInputForCurves = false;
                        OnPropertyChanged(nameof(UseCurrentInputForCurves));
                        OnPropertyChanged(nameof(ShowAnalysisOverlay));
                        OnPropertyChanged(nameof(GraphBasisNoteText));
                    }

                    // パネル切替（単一⇔3分割）を先に通知
                    OnPropertyChanged(nameof(IsMultiGraphVisible));
                    OnPropertyChanged(nameof(IsSingleGraphVisible));
                    OnPropertyChanged(nameof(PileSegmentLabel));
                    OnPropertyChanged(nameof(IsDistributedModeOptionVisible));
                    OnPropertyChanged(nameof(IsPureTheoreticalOptionVisible));

                    // 杭区間の一覧はグラフ種別で中身が変わる (NMINT / QNINT には「すべて」を
                    // 入れない)。描画側の分岐でも呼んでいるが、描画は結果が無い等の理由で
                    // 途中で戻ることがあり、そのときドロップダウンが前の種別のまま残る。
                    // 一覧の整合は描画の成否と切り離してここで取る。
                    EnsurePileSegmentOptionsForCurrentGraph();

                    UpdateGraph();
                    UpdatePileSegmentDetails();
                }
            }
        }

        public ObservableCollection<string> LoadCaseOptions { get; }

        private string _loadCaseOption;
        public string LoadCaseOption
        {
            get => _loadCaseOption;
            set
            {
                if (SetProperty(ref _loadCaseOption, value))
                {
                    UpdateGraph();
                }
            }
        }

        // 荷重ケースオプション描画
        private bool _isLoadCaseOptionVisible;
        public bool IsLoadCaseOptionVisible
        {
            get => _isLoadCaseOptionVisible;
            set
            {
                if (SetProperty(ref _isLoadCaseOptionVisible, value))
                {
                    UpdateGraph();
                }
            }
        }

        private string _selectedLoadCaseOption;
        public string SelectedLoadCaseOption
        {
            get => _selectedLoadCaseOption;
            set
            {
                if (SetProperty(ref _selectedLoadCaseOption, value))
                {
                    UpdateGraph();
                }
            }
        }

        // 案 C (2026-04-24): 水平地盤反力 / ばね割線剛性 を「単位長さあたり」表示に切替。
        // false: 総量 (kN, kN/m) + 折線 (従来挙動)
        // true : 単位長さあたり (kN/m, kN/m²) + ステップグラフ (分布風)
        private bool _isDistributedMode;
        public bool IsDistributedMode
        {
            get => _isDistributedMode;
            set
            {
                if (SetProperty(ref _isDistributedMode, value))
                {
                    UpdateGraph();
                    OnPropertyChanged(nameof(IsPureTheoreticalOptionVisible));
                }
            }
        }

        // 分布モード内での表示切替: FEM 実測へ比例スケール か 純理論値か
        // false (既定): 上下寄与の合計が FEM 実測と一致するよう scale_k = F_actual/F_theory を乗ずる
        // true         : scale_k = 1 (純理論値のみ、土層パラメータ差がそのまま見える)
        private bool _isPureTheoreticalMode;
        public bool IsPureTheoreticalMode
        {
            get => _isPureTheoreticalMode;
            set
            {
                if (SetProperty(ref _isPureTheoreticalMode, value))
                {
                    UpdateGraph();
                }
            }
        }

        // XAML から Visibility 制御用
        public bool IsDistributedModeOptionVisible => SelectedGraphOption == "杭周地盤変位反力";
        public bool IsPureTheoreticalOptionVisible => IsDistributedModeOptionVisible && IsDistributedMode;

        private ObservableCollection<LoadCombinationChoice> _loadCombinationOptions;
        public ObservableCollection<LoadCombinationChoice> LoadCombinationOptions
        {
            get => _loadCombinationOptions;
            set
            {
                if (SetProperty(ref _loadCombinationOptions, value))
                {
                    UpdateGraph();
                }
            }
        }

        // 荷重組合せオプション描画
        private bool _isLoadCombinationOptionVisible;
        public bool IsLoadCombinationOptionVisible
        {
            get => _isLoadCombinationOptionVisible;
            set
            {
                if (SetProperty(ref _isLoadCombinationOptionVisible, value))
                {
                    UpdateGraph();
                }
            }
        }

        // 選んだ組合せは番号で持つ (表示名は係数を丸めた文字列で、重なりうる。LoadCombinationChoice 参照)
        private LoadCombinationChoice _selectedLoadCombinationOption;
        public LoadCombinationChoice SelectedLoadCombinationOption
        {
            get => _selectedLoadCombinationOption;
            set
            {
                if (SetProperty(ref _selectedLoadCombinationOption, value))
                {
                    UpdateGraph();
                }
            }
        }

        private ObservableCollection<string> _pileOptions;
        public ObservableCollection<string> PileOptions
        {
            get => _pileOptions;
            set
            {
                if (SetProperty(ref _pileOptions, value))
                {
                    UpdateGraph();
                }
            }
        }

        private string _selectedPileOption;
        public string SelectedPileOption
        {
            get => _selectedPileOption;
            set
            {
                if (SetProperty(ref _selectedPileOption, value))
                {
                    UpdateGraph();
                    UpdatePileSegmentDetails();
                }
            }
        }

        private ObservableCollection<string> _pileBodyRefOptions;
        public ObservableCollection<string> PileBodyRefOptions
        {
            get => _pileBodyRefOptions;
            set
            {
                if (SetProperty(ref _pileBodyRefOptions, value))
                {
                    UpdateGraph();
                }
            }
        }

        private string _selectedPileBodyRef;
        public string SelectedPileBodyRef
        {
            get => _selectedPileBodyRef;
            set
            {
                if (SetProperty(ref _selectedPileBodyRef, value))
                {
                    var pileBody = InputModel.GetPileBodyByPileBodyRef(_selectedPileBodyRef);
                    int segmentsCount = pileBody?.PileBodySegments?.Count ?? 0;
                    var options = BuildPileSegmentOptions(segmentsCount);
                    PileSegmentOptions = options;

                    // 具体的な区間が要るグラフ (NMINT / QNINT) では「すべて」に戻さない。
                    // 戻すと区間が決まらず、軸だけ描いて終わる = 杭体を変えても絵が出ない。
                    // それ以外は従来どおり「すべて」へ戻す。
                    SelectedPileSegmentOption = RequiresConcretePileSegment
                        ? ResolvePileSegmentOption(options)
                        : UiText.All;

                    // 選択肢も選択値も変わらなかった場合 (区間数が同じで同じ区間を選び直した等)
                    // 上の 2 つの setter は発火しないので、ここで必ず 1 回描き直す。
                    UpdateGraph();
                }
            }
        }

        // 杭体オプション描画
        private bool _isPileBodyOptionVisible;
        public bool IsPileBodyOptionVisible
        {
            get => _isPileBodyOptionVisible;
            set
            {
                if (SetProperty(ref _isPileBodyOptionVisible, value))
                {
                    UpdateGraph();
                }
            }
        }

        private ObservableCollection<string> _pileSegmentOptions;
        public ObservableCollection<string> PileSegmentOptions
        {
            get => _pileSegmentOptions;
            set
            {
                if (SetProperty(ref _pileSegmentOptions, value))
                {
                    UpdateGraph();
                }
            }
        }


        private string _selectedPileSegmentOption = UiText.All;
        public string SelectedPileSegmentOption
        {
            get => _selectedPileSegmentOption;
            set
            {
                if (SetProperty(ref _selectedPileSegmentOption, value))
                {
                    UpdateGraph();
                    UpdatePileSegmentDetails();
                }
            }
        }

        /// <summary>
        /// 選択中の杭区間番号（1 始まり）。<see cref="UiText.All"/>（すべて）のときは 0。
        /// </summary>
        public int SelectedPileSegmentNo
        {
            get => int.TryParse(_selectedPileSegmentOption, out int n) ? n : 0;
            set => SelectedPileSegmentOption = value <= 0 ? UiText.All : value.ToString();
        }

        /// <summary>
        /// 表示中のグラフが「具体的な杭区間」を必要とするか。
        ///
        /// NMINT / QNINT は 1 区間ぶんの断面から限界曲線を作るため、区間が「すべて」だと
        /// 描くものが決まらず、軸だけ描いて終わる。
        /// p-y / M-φ / EI-φ は「すべて」を全区間の重ね描きとして扱えるので対象外。
        /// 「定着部NMINT」は杭区間を使わない (IsPileSegmentOptionVisible = false) ので、
        /// 前方一致では拾われない点に注意。
        /// </summary>
        internal bool RequiresConcretePileSegment =>
            SelectedGraphOption != null
            && (SelectedGraphOption.StartsWith("NMINT", StringComparison.Ordinal)
                || SelectedGraphOption.StartsWith("QNINT", StringComparison.Ordinal));

        /// <summary>
        /// 杭区間の選択肢を組み立てる。
        ///
        /// 「すべて」は<b>それを描けるグラフにだけ</b>入れる。
        /// NMINT / QNINT は 1 区間ぶんの断面から限界曲線を作るので「すべて」では描くものが
        /// 決まらず、選ばれると軸だけの空グラフになる。選ばせない形にしておく。
        /// </summary>
        internal ObservableCollection<string> BuildPileSegmentOptions(int count)
        {
            var options = new ObservableCollection<string>();
            if (!RequiresConcretePileSegment) options.Add(UiText.All);
            foreach (int i in Enumerable.Range(1, count)) options.Add(i.ToString());
            return options;
        }

        /// <summary>
        /// 杭区間の選択肢が入れ替わったときに、選び直す値を決める。
        ///
        /// 直前の番号が新しい選択肢にもあれば維持する。無ければ、
        /// 具体的な区間が要るグラフでは先頭の区間、そうでなければ「すべて」。
        /// </summary>
        internal string ResolvePileSegmentOption(ObservableCollection<string> options)
        {
            if (options == null || options.Count == 0) return UiText.All;

            bool needsConcrete = RequiresConcretePileSegment;
            string current = _selectedPileSegmentOption;

            // いまの選択がそのまま使えるなら維持する。
            // ただし具体的な区間が要るグラフで「すべて」のままは使えない。
            if (options.Contains(current) && !(needsConcrete && current == UiText.All))
                return current;

            return needsConcrete
                ? options.FirstOrDefault(o => o != UiText.All) ?? UiText.All
                : UiText.All;
        }

        // p-y グラフ時は「杭要素番号」、他（杭体区間を指す場合）は「杭区間番号」
        public string PileSegmentLabel =>
            SelectedGraphOption == "水平地盤反力度p-y" ? "杭要素番号:" : "杭区間番号:";

        private string _selectedPileSegmentDetails = string.Empty;
        /// <summary>水平地盤反力度p-y グラフで選択中杭要素に対応する地盤/深さ等の詳細。
        /// 複数杭選択時は共通する値のみ表示、差異がある項目は「—」。</summary>
        public string SelectedPileSegmentDetails
        {
            get => _selectedPileSegmentDetails;
            private set => SetProperty(ref _selectedPileSegmentDetails, value);
        }

        // 各グラフ共通のホバー用: Scatter → 詳細文字列（p-y, M-φ/EI-φ, 杭頭M-θ 等で利用）
        private readonly Dictionary<ScottPlot.Plottables.Scatter, string> _graphHoverMap = [];

        /// <summary>
        /// 描画メソッドが Scatter を登録するためのマップ。
        /// </summary>
        internal Dictionary<ScottPlot.Plottables.Scatter, string> GraphHoverMap => _graphHoverMap;


        // コンストラクタ
        public GraphViewModel(MainWindowViewModel mainWindowViewModel)
        {
            _mainWindowViewModel = mainWindowViewModel;
            // N-M・Q-N 図の性能グレードの既定は、検定と同じく基本設定のグレード (未設定なら A)
            _selectedSeismicGrade = LimitStateRule.GradeOf(InputModel?.FundamentalInput);
            IsHorizontalAnalysisDone = _mainWindowViewModel.IsHorizontalAnalysisDone;
            IsVerticalAnalysisDone = _mainWindowViewModel.IsVerticalAnalysisDone;
            IsGroupPileSettlementAnalysisDone = _mainWindowViewModel.IsGroupPileSettlementAnalysisDone;
            IsVerticalBeamAnalysisDone = _mainWindowViewModel.IsVerticalBeamAnalysisDone;

            // フィルタ: 全部 / レベル絞り込み / 個別ケース
            LoadCaseOptions = [UiText.All, LoadCaseFilterLevel1, LoadCaseFilterLevel2];
            foreach (LoadCase loadCase in InputModel.LoadCasesInput.AllLoadCases)
            {
                LoadCaseOptions.Add(loadCase.LoadName);
            }
            SelectedLoadCaseOption = LoadCaseOptions[0]; // 初期値

            LoadCombinationOptions = new(LoadCombinationChoice.Build(InputModel.LoadCasesInput.LoadCombinations));
            SelectedLoadCombinationOption = LoadCombinationOptions[0]; // 初期値

            PileOptions = [UiText.All];
            foreach (PileLayoutDataItem pile in InputModel.PileLayoutItems)
            {
                PileOptions.Add($"{pile.No}" + "X:" + pile.X + "Y:" + pile.Y + "Z:" + pile.Z);
            }
            SelectedPileOption = PileOptions[0]; // 初期値

            PileBodyRefOptions = [];
            foreach (PileBodyInput pileBody in InputModel.PileBodies)
            {
                PileBodyRefOptions.Add(pileBody.PileBodyRef);
            }
            SelectedPileBodyRef = PileBodyRefOptions[0]; // 初期値
            SelectedPileSegmentNo = 1; // 初期値

            // 通り心
            foreach (var gridItem in InputModel.GridXItems)
            {
                gridItem.SetPiles(InputModel.PileLayoutItems, 90, 0.1);
            }
            foreach (var gridItem in InputModel.GridYItems)
            {
                gridItem.SetPiles(InputModel.PileLayoutItems, 0, 0.1);
            }

            GridOptions = [];
            foreach (var gridItem in InputModel.GridXItems)
            {
                GridOptions.Add(gridItem.Name + "(X=" + $"{gridItem.Coord:N1}" + ")");
            }
            foreach (var gridItem in InputModel.GridYItems)
            {
                GridOptions.Add(gridItem.Name + "(Y=" + $"{gridItem.Coord:N1}" + ")");
            }
        }

        // イニシャル
        public void Initialize()
        {
            // 状態に応じて初期化や表示内容を切り替える
            if (IsHorizontalAnalysisDone)
            {
                GraphOptions.Clear();
                GraphOptions.Add("慣性力作用点荷重変形関係");
                //GraphOptions.Add("杭頭応力変形関係F");
                //GraphOptions.Add("杭頭応力変形関係M");
                //GraphOptions.Add("杭応力F");
                //GraphOptions.Add("杭応力M");
                //GraphOptions.Add("杭変位UH");
                GraphOptions.Add("杭変位応力");
                GraphOptions.Add("NMINT");
                GraphOptions.Add("QNINT");
                GraphOptions.Add("杭頭M-θ");
                GraphOptions.Add("杭体M-φ");
                GraphOptions.Add("杭体EI-φ");
                GraphOptions.Add("杭周地盤変位反力");
                GraphOptions.Add("水平地盤反力度p-y");
                // 土圧合力ばねが存在する場合のみ追加
                if (AnaModel.HorizontalSoilSprings.Any(s => s.NodeI?.Name == FEM.FemNodeNaming.Embedment))
                    GraphOptions.Add("土圧合力ばね");

                // FT-Pile / キャプテンパイル M-θ グラフ（該当する杭頭タイプが存在する場合のみ）
                if (InputModel.PileBodies.Any(pb => pb.PileTopType?.Contains("FT-Pile構法") == true))
                    GraphOptions.Add("FTPileM-θ");
                if (InputModel.PileBodies.Any(pb => pb.PileTopType?.Contains("キャプテンパイル工法") == true))
                    GraphOptions.Add("キャプテンパイルM-θ");

                // 鉄筋定着工法・定着筋方式で、杭頭が設定済みの場合のみ定着部NMINT
                if (InputModel.PileBodies.Any(pb =>
                    (pb.PileTopType?.Contains("鉄筋定着工法") == true ||
                     pb.PileTopType?.Contains("定着筋方式") == true) &&
                    pb.PileTop?.ConcreteOutDia > 0 &&
                    pb.PileTop?.MainBarNum1 > 0))
                    GraphOptions.Add("定着部NMINT");

            }
            if (IsVerticalAnalysisDone)
            {
                GraphOptions.Add("荷重沈下曲線");
                GraphOptions.Add("沈下 単杭");
            }
            if (IsGroupPileSettlementAnalysisDone)
            {
                GraphOptions.Add("沈下 群杭");
            }
            if (IsVerticalAnalysisDone && IsGroupPileSettlementAnalysisDone)
            {
                GraphOptions.Add("沈下 単杭+群杭");
            }
            if (IsVerticalBeamAnalysisDone)
            {
                GraphOptions.Add("沈下 基礎梁考慮単杭");
            }
            if (IsVerticalBeamAnalysisDone && IsGroupPileSettlementAnalysisDone)
            {
                GraphOptions.Add("沈下 基礎梁考慮単杭+群杭");
            }
            if (_mainWindowViewModel.HasGroupSettlementBeamAwareCases)
            {
                // 群杭ぶんだけと、杭頭の沈下 (単杭沈下＋群杭沈下)。後者のキーは以前のまま (表示名は SettlementTypeNames.Graph)
                GraphOptions.Add(SettlementTypeNames.GraphGroupWithBeam);
                GraphOptions.Add("沈下 杭矩形(基礎梁考慮)");
            }

            if (GraphOptions.Count > 0 && string.IsNullOrEmpty(SelectedGraphOption))
            {
                SelectedGraphOption = GraphOptions[0];
            }

            // 解析結果に基づいて液状化オプションを更新
            UpdateLiquefactionOptions();
        }

        // Undo / Redo はこの ViewModel には置かない。解析結果を見るだけで入力を編集しないので、
        // 戻すものが無い。以前はコマンドと Ctrl+Z / Ctrl+Y の割り当てがあったが、
        // この画面は履歴に何も積まないので押しても無反応だった (2026-09-12 に撤去)。

        [RelayCommand]
        private void OnClose()
        {
            RequestClose?.Invoke(this, EventArgs.Empty);
        }

        // M-φ曲線から指定曲率に対応するモーメントを線形補間で取得
        private static double InterpolateMomentFromCurve(List<double> phis, List<double> moments, double phi)
        {
            if (phis == null || moments == null || phis.Count < 2 || phis.Count != moments.Count)
                return 0.0;

            phi = Math.Abs(phi); // 曲率は正値で評価

            // 範囲外チェック
            if (phi <= phis[0]) return moments[0];
            if (phi >= phis[^1]) return moments[^1];

            // 線形補間
            for (int i = 0; i < phis.Count - 1; i++)
            {
                if (phi >= phis[i] && phi <= phis[i + 1])
                {
                    double t = (phi - phis[i]) / (phis[i + 1] - phis[i]);
                    return moments[i] + t * (moments[i + 1] - moments[i]);
                }
            }

            return moments[^1];
        }

        // プロット
        private void ConfigurePlot(
            WpfPlot wpfPlot,
            Crosshair crosshair,
            string CrosshairPositionText,
            string title,
            string xLabel,
            string yLabel,
            int decimalPlacesX = 1,
            int decimalPlacesY = 1)

        {
            if (SelectedGraphOption.StartsWith('杭'))
            {
                if (xLabel.StartsWith('F') || xLabel.StartsWith('Q'))
                { title = "せん断力"; }
                else if (xLabel.StartsWith('M'))
                { title = "曲げモーメント"; }
                else if (xLabel.StartsWith('U'))
                { title = "変位・地盤変位"; }
                else
                { title = xLabel; }
            }
            if (OperatingSystem.IsWindowsVersionAtLeast(7, 0))
            {
                wpfPlot.Plot.Axes.Title.Label.Text = title;
                wpfPlot.Plot.Axes.Title.Label.FontName = Fonts.Detect(title);

                wpfPlot.Plot.Axes.Bottom.Label.Text = xLabel;
                wpfPlot.Plot.Axes.Bottom.Label.FontName = Fonts.Detect(xLabel);

                wpfPlot.Plot.Axes.Left.Label.Text = yLabel;
                wpfPlot.Plot.Axes.Left.Label.FontName = Fonts.Detect(yLabel);

                // 凡例フォント: 日本語テキスト（「最終」等）を含むため、日本語対応フォントを使用
                wpfPlot.Plot.Legend.FontName = Fonts.Detect("最終");

                Color grayColor = new(128, 128, 128, 255);
                wpfPlot.Plot.Add.VerticalLine(0, 1, grayColor);
                wpfPlot.Plot.Add.HorizontalLine(0, 1, grayColor);

                wpfPlot.Plot.Axes.AutoScale();
                wpfPlot.Plot.Axes.AutoScaleExpandX();
                wpfPlot.Plot.Axes.AutoScaleExpandY();
            }

            //int decimalPlacesX = 3;
            //int decimalPlacesY = 3;
            // クロスヘアの初期化
            crosshair = PlotHelper.InitCrosshair(wpfPlot, ScottPlot.Color.FromSKColor(NikkenSKColor.SkyBlue));
            if (SelectedGraphOption.StartsWith('杭'))
            {
                if (xLabel.StartsWith('F'))
                { decimalPlacesX = 1; }
                else if (xLabel.StartsWith('M'))
                { decimalPlacesX = 1; }
                else if (xLabel.StartsWith('U'))
                { decimalPlacesX = 1; }
                else
                { decimalPlacesX = 1; }
            }
            else if (SelectedGraphOption.StartsWith("NMINT") || SelectedGraphOption.StartsWith("QNINT"))
            {
                decimalPlacesX = 1;
                decimalPlacesY = 1;
            }
            else if (SelectedGraphOption.StartsWith("慣性力作用点荷重変形関係"))
            {
                decimalPlacesX = 1;
                decimalPlacesY = 1;
            }
            else if (SelectedGraphOption.StartsWith("杭頭M-θ") ||
                     SelectedGraphOption == "FTPileM-θ" || SelectedGraphOption == "キャプテンパイルM-θ")
            {
                decimalPlacesX = 4;
                decimalPlacesY = 1;
            }

            wpfPlot.MouseMove += (s, e) => PlotHelper.WpfPlot_MouseMove(s, e, CrosshairPositionText, xLabel, yLabel, decimalPlacesX, decimalPlacesY);
            if (OperatingSystem.IsWindowsVersionAtLeast(7, 0))
            {
                wpfPlot.Refresh();
            }
        }

        // UpdateGraph 再入防止フラグ
        // Is*Visible などの property setter がここから再帰的に UpdateGraph を呼ぶと
        // Plot.Clear 後に scatter が累積してレジェンドが多重表示されるため、
        // 最外側の呼び出しのみ実処理を行う。
        private bool _isUpdatingGraph;

        // グラフ更新メソッド
        public void UpdateGraph()
        {
            if (WpfPlot == null) return;
            if (SelectedGraphOption == null) return;
            if (_isUpdatingGraph) return; // 再帰・多重呼び出しを抑制
            _isUpdatingGraph = true;
            try
            {
                // グラフの種類ごとに所要時間・メモリを記録する (PerfLog)。件数は杭の本数
                using var perf = PileDesign.Common.PerfLog.Measure($"グラフ ({SelectedGraphOption})",
                    InputModel?.PileLayoutItems?.Count ?? 0, "本の杭");
                _missingReferences.Clear();
                try
                {
                    UpdateGraphCore();
                }
                catch (PileDesign.Common.DiagnosticException ex)
                {
                    // 入力の参照が切れていて描けない (どの杭・杭体かを持っている)。グラフの窓に理由を出し、落とさない
                    Serilog.Log.Warning("[グラフ] {Graph} を描けません: {Diagnostic}", SelectedGraphOption,
                        string.Join(" / ", ex.Diagnostics.Select(d => d.ToLogLine())));
                    GraphErrorMessage = $"このグラフを描けません。{ex.Message}";
                }
                catch (NullReferenceException) when (AnaModel == null)
                {
                    // 開いたままの間に解析結果が無くなった (新規作成・別のファイルを開く・結果の破棄)。
                    // 以前はここで例外がアプリ全体まで届き、「予期しないエラー」になった
                    GraphErrorMessage = "解析結果がありません (新規作成・ファイルを開く・入力の変更などで結果が無くなりました)。解析をやり直してから開き直してください。";
                }
                // 参照が切れた杭を飛ばして描いたときは、空欄が正常な結果に見えないよう、飛ばした杭を書く
                if (DescribeMissingReferences(_missingReferences) is { } missing)
                    GraphInfoMessage = string.IsNullOrEmpty(GraphInfoMessage) ? missing : GraphInfoMessage + "\n" + missing;
            }
            finally
            {
                _isUpdatingGraph = false;
            }
        }

        // ── 番号の参照が切れた杭 (描かずに飛ばした杭) ──
        private readonly List<string> _missingReferences = [];

        /// <summary>杭の杭体。無ければ飛ばした杭として記録して null。</summary>
        private PileBodyInput? PileBodyOrNote(PileLayoutDataItem pile)
        {
            var body = InputModel?.PileBodyAt(pile.PileBodyNo);
            if (body == null) NoteMissing($"杭 No.{pile.No} (杭体番号 {pile.PileBodyNo} の杭体がありません)");
            return body;
        }

        /// <summary>杭の土層-杭セット。無ければ飛ばした杭として記録して null。</summary>
        private SoilPile? SoilPileOrNote(PileLayoutDataItem pile)
        {
            var soilPile = pile.SoilPileAt(InputModel);
            if (soilPile == null) NoteMissing($"杭 No.{pile.No} (土層-杭セットがありません)");
            return soilPile;
        }

        private void NoteMissing(string text)
        {
            if (!_missingReferences.Contains(text)) _missingReferences.Add(text);
        }

        /// <summary>飛ばした杭の知らせ (無ければ null)。</summary>
        internal static string? DescribeMissingReferences(IReadOnlyCollection<string> missing)
            => missing.Count == 0 ? null
               : "入力の番号の参照が切れているため、次の杭は描いていません (杭配置で杭体・地盤を選び直すか、要素分割をやり直してください): "
                 + string.Join("、", missing.Take(10)) + (missing.Count > 10 ? $" ほか {missing.Count - 10} 本" : "");

        private void UpdateGraphCore()
        {
            WpfPlot.Plot.Clear();
            WpfPlot1.Plot.Clear();
            WpfPlot2.Plot.Clear();
            WpfPlot3.Plot.Clear();

            GraphErrorMessage = null;
            GraphInfoMessage = null;

            // 限界状態オプションをデフォルトで非表示
            IsLimitStateOptionVisible = false;
            IsMonQdSliderVisible = false;
            IsSeismicGradeOptionVisible = false;
            IsStressRangeEnvelopeOptionVisible = false;

            if (SelectedGraphOption.StartsWith("杭頭応力変形関係"))
            {
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = false;
                IsPileBodyOptionVisible = false;
                IsPileSegmentOptionVisible = false;
                IsLiquefactionOptionVisible = true;
                IsGridOptionVisible = false;

                SelectedPileOption = UiText.All;

                if (SelectedLoadCaseOption == "VL0" || SelectedLoadCaseOption == "VLadd" || SelectedLoadCaseOption == "VL")
                {
                    if (OperatingSystem.IsWindowsVersionAtLeast(7, 0))
                    {
                        WpfPlot.Plot.Clear();
                        WpfPlot.Refresh();
                    }
                    return;
                }

                foreach (PileLayoutDataItem pileLayoutDataItem in GetSelectedPileLayouts())
                {
                    var beams = pileLayoutDataItem.Beams;
                    if (!HasAnalysisElements(pileLayoutDataItem)) continue;

                    foreach (LoadCase loadCase in GetSelectedLoadCases())
                    {
                        foreach (LoadCombination loadCombination in GetSelectedLoadCombinations())
                        {
                            foreach (var isLiquefaction in SelectedLiquefactionCases)
                            {
                                int lastStep = AnaModel.GetAnalysisLastStep(loadCase, loadCombination, isLiquefaction);
                                // 解析結果がない場合はスキップ
                                if (lastStep < 0) continue;

                                // 杭頭
                                List<double> beamZs = [beams[0].NodeI.Coord.Z];
                                List<double> beamForces = [0];

                                for (int step = 0; step <= lastStep; step++)
                                {
                                    beamZs.Add(beams[0].NodeI.GetNodeResult(AnaModel, loadCase, loadCombination, isLiquefaction, step).CumulativeDisp.Uh);

                                    var result = beams[0].GetBeamResult(AnaModel, loadCase, loadCombination, isLiquefaction, step);
                                    if (SelectedGraphOption.EndsWith("Fy"))
                                    {
                                        beamForces.Add(result.CumulativeForce.Fyi);
                                    }
                                    else if (SelectedGraphOption.EndsWith("Fz"))
                                    {
                                        beamForces.Add(result.CumulativeForce.Fzi);
                                    }
                                    else if (SelectedGraphOption.EndsWith('F'))
                                    {
                                        beamForces.Add(result.CumulativeForce.Fi);
                                    }
                                    else if (SelectedGraphOption.EndsWith("My"))
                                    {
                                        beamForces.Add(result.CumulativeForce.Myi);
                                    }
                                    else if (SelectedGraphOption.EndsWith("Mz"))
                                    {
                                        beamForces.Add(result.CumulativeForce.Mzi);
                                    }
                                    else if (SelectedGraphOption.EndsWith('M'))
                                    {
                                        beamForces.Add(result.CumulativeForce.Mi);
                                    }
                                }

                                if (OperatingSystem.IsWindowsVersionAtLeast(7, 0))
                                {
                                    var scatter = WpfPlot.Plot.Add.Scatter(beamZs, beamForces);
                                    scatter.LegendText = GetPileLegendText(loadCase, loadCombination, isLiquefaction, pileLayoutDataItem);
                                }
                            }
                        }
                    }
                }

                string axisY = SelectedGraphOption switch
                {
                    var s when s.EndsWith("Fy") => "Fy (kN)",
                    var s when s.EndsWith("Fz") => "Fz (kN)",
                    var s when s.EndsWith('F') => "F (kN)",
                    var s when s.EndsWith("My") => "My (kNm)",
                    var s when s.EndsWith("Mz") => "Mz (kNm)",
                    var s when s.EndsWith('M') => "M (kNm)",
                    _ => string.Empty
                };

                ConfigurePlot(WpfPlot, MyCrosshair, "CrosshairPositionText", SelectedGraphOption, "水平変位(mm)", axisY);
                WpfPlot.Plot.ShowLegend();
                WpfPlot.Refresh();

            }
            else if (SelectedGraphOption.StartsWith("慣性力作用点荷重変形関係"))
            {
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = false;
                IsPileBodyOptionVisible = false;
                IsPileSegmentOptionVisible = false;
                IsLiquefactionOptionVisible = true;
                IsGridOptionVisible = false;

                SelectedPileOption = UiText.All;

                // 杭地盤ばねと土圧合力ばねを分類
                var pileSoilSprings = AnaModel.HorizontalSoilSprings
                    .Where(s => s.Name.StartsWith("杭地盤ばね")).ToList();
                var doatsuSoilSprings = AnaModel.HorizontalSoilSprings
                    .Where(s => s.NodeI?.Name == FEM.FemNodeNaming.Embedment).ToList();

                // 重複描画防止: 同一 (LoadName, Angle, Combination.Name, IsLiq) を二重にプロットしない
                var plottedKeys = new HashSet<string>();

                // ホバーポップアップ用マップをクリア
                _graphHoverMap.Clear();

                foreach (LoadCase loadCase in GetSelectedLoadCases())
                {
                    foreach (LoadCombination loadCombination in GetSelectedLoadCombinations()
                    )
                    {
                        foreach (var isLiquefaction in SelectedLiquefactionCases)
                        {
                            int lastStep = AnaModel.GetAnalysisLastStep(loadCase, loadCombination, isLiquefaction);
                            // 解析結果がない場合はスキップ
                            if (lastStep < 0) continue;

                            // 重複スキップ
                            string dedupKey = $"{loadCase?.LoadName}@{loadCase?.LoadAngle:F2}|{loadCombination?.Name}|{isLiquefaction}";
                            if (!plottedKeys.Add(dedupKey)) continue;

                            List<double> disps = [0];
                            List<double> forces = [0];
                            List<double> pileSoilForces = [0];
                            List<double> doatsuSoilForces = [0];

                            for (int step = 0; step <= lastStep; step++)
                            {
                                NodeResult nodeResult = AnaModel.Nodes[0].GetNodeResult(AnaModel, loadCase, loadCombination, isLiquefaction, step);
                                double dispMm = nodeResult.CumulativeDisp.Uh * 1000.0;
                                disps.Add(dispMm);
                                forces.Add(nodeResult.CumulativedLoad.GetHorizontalAbsLoad());

                                // 杭地盤ばね反力の合計（作用荷重方向成分）
                                double pileSumFx = 0, pileSumFy = 0;
                                foreach (var spring in pileSoilSprings)
                                {
                                    var result = spring.ResultLookup.At(loadCase, loadCombination, isLiquefaction, step);
                                    if (result?.CumulativeForce != null)
                                    {
                                        pileSumFx += result.CumulativeForce.Fxi;
                                        pileSumFy += result.CumulativeForce.Fyi;
                                    }
                                }
                                // 載荷方向への射影
                                double radLC = PileDesign.Common.Units.DegToRad(loadCase.LoadAngle);
                                double cosLC = Math.Cos(radLC);
                                double sinLC = Math.Sin(radLC);
                                pileSoilForces.Add(pileSumFx * cosLC + pileSumFy * sinLC);

                                // 土圧合力ばね反力の合計（作用荷重方向成分）
                                double doatsuSumFx = 0, doatsuSumFy = 0;
                                foreach (var spring in doatsuSoilSprings)
                                {
                                    var result = spring.ResultLookup.At(loadCase, loadCombination, isLiquefaction, step);
                                    if (result?.CumulativeForce != null)
                                    {
                                        doatsuSumFx += result.CumulativeForce.Fxi;
                                        doatsuSumFy += result.CumulativeForce.Fyi;
                                    }
                                }
                                doatsuSoilForces.Add(doatsuSumFx * cosLC + doatsuSumFy * sinLC);
                            }

                            string legend = GetGeneralLegendText(loadCase, loadCombination, isLiquefaction);

                            // ケースごとに共通の色を決定（3 系列を同色に揃え、線種で区別）
                            var caseColor = GetCaseColor(plottedKeys.Count - 1);

                            // ホバー共通情報
                            string hoverHeader = $"ケース: {loadCase.LoadName}@{loadCase.LoadAngle:F0}°\n"
                                + $"組合せ: cmb{loadCombination.No} "
                                + $"(αL={loadCombination.Alpha1:F2}/βU={loadCombination.Beta1:F2}/βL={loadCombination.Beta2:F2})\n"
                                + $"液状化: {(isLiquefaction ? "考慮" : "非考慮")}\n"
                                + $"ステップ数: {lastStep}";

                            var scatter = WpfPlot.Plot.Add.Scatter(disps, forces);
                            scatter.LegendText = $"慣性力 {legend}";
                            scatter.Color = caseColor;
                            scatter.MarkerStyle.FillColor = caseColor;
                            scatter.MarkerStyle.LineColor = caseColor;
                            _graphHoverMap[scatter] = hoverHeader
                                + $"\n系列: 作用点水平荷重"
                                + $"\n最終 変位: {disps[^1]:N2} mm"
                                + $"\n最終 荷重: {forces[^1]:N1} kN";

                            if (pileSoilSprings.Count > 0)
                            {
                                var scatterPile = WpfPlot.Plot.Add.Scatter(disps, pileSoilForces);
                                scatterPile.LegendText = $"杭地盤ばね反力 {legend}";
                                scatterPile.LineStyle.Pattern = ScottPlot.LinePattern.Dashed;
                                scatterPile.Color = caseColor;
                                scatterPile.MarkerStyle.FillColor = caseColor;
                                scatterPile.MarkerStyle.LineColor = caseColor;
                                _graphHoverMap[scatterPile] = hoverHeader
                                    + $"\n系列: 杭地盤ばね反力合計"
                                    + $"\n最終 変位: {disps[^1]:N2} mm"
                                    + $"\n最終 反力: {pileSoilForces[^1]:N1} kN"
                                    + $"\nばね本数: {pileSoilSprings.Count}";
                            }

                            if (doatsuSoilSprings.Count > 0)
                            {
                                var scatterDoatsu = WpfPlot.Plot.Add.Scatter(disps, doatsuSoilForces);
                                scatterDoatsu.LegendText = $"土圧合力ばね反力 {legend}";
                                scatterDoatsu.LineStyle.Pattern = ScottPlot.LinePattern.Dotted;
                                scatterDoatsu.Color = caseColor;
                                scatterDoatsu.MarkerStyle.FillColor = caseColor;
                                scatterDoatsu.MarkerStyle.LineColor = caseColor;
                                _graphHoverMap[scatterDoatsu] = hoverHeader
                                    + $"\n系列: 土圧合力ばね反力合計"
                                    + $"\n最終 変位: {disps[^1]:N2} mm"
                                    + $"\n最終 反力: {doatsuSoilForces[^1]:N1} kN"
                                    + $"\nばね本数: {doatsuSoilSprings.Count}";
                            }
                        }
                    }
                }
                ConfigurePlot(WpfPlot, MyCrosshair, "CrosshairPositionText", SelectedGraphOption, "作用点変形 (mm)", "作用点水平荷重(kN)");
                WpfPlot.Plot.ShowLegend();
                WpfPlot.Refresh();
            }
            else if (SelectedGraphOption.StartsWith("杭応力"))
            {
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = true;
                IsPileBodyOptionVisible = false;
                IsPileSegmentOptionVisible = false;
                IsLiquefactionOptionVisible = true;
                IsGridOptionVisible = false;

                (string forceType, string unit) = SelectedGraphOption switch
                {
                    var s when s.EndsWith("Fy") => ("Fy", "kN"),
                    var s when s.EndsWith("Fz") => ("Fz", "kN"),
                    var s when s.EndsWith('F') => ("F", "kN"),
                    var s when s.EndsWith("My") => ("My", "kNm"),
                    var s when s.EndsWith("Mz") => ("Mz", "kNm"),
                    var s when s.EndsWith('M') => ("M", "kNm"),
                    _ => (string.Empty, string.Empty)
                };

                DrawPileForce(WpfPlot, MyCrosshair, "CrosshairPositionText", forceType, unit);
            }

            else if (SelectedGraphOption.StartsWith("杭変位") && SelectedGraphOption != "杭変位応力")
            {
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = true;
                IsPileBodyOptionVisible = false;
                IsPileSegmentOptionVisible = false;
                IsLiquefactionOptionVisible = true;
                IsGridOptionVisible = false;

                (string dispType, string unit) = SelectedGraphOption switch
                {
                    var s when s.EndsWith("UX") => ("UX", "m"),
                    var s when s.EndsWith("UY") => ("UY", "m"),
                    var s when s.EndsWith("UH") => ("UH", "m"),  // 旧 "U" を "UH" にリネーム (節点変位ドロップダウンと統一)
                    _ => (string.Empty, string.Empty)
                };

                DrawPileDisp(WpfPlot, MyCrosshair, "CrosshairPositionText", dispType, unit);
            }

            else if (SelectedGraphOption.StartsWith("NMINT"))
            {
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = false;
                IsPileBodyOptionVisible = true;
                IsPileSegmentOptionVisible = true;
                IsLiquefactionOptionVisible = false;
                IsGridOptionVisible = false;
                IsSeismicGradeOptionVisible = true;
                IsStressRangeEnvelopeOptionVisible = true;

                WpfPlot.Plot.Clear();
                _graphHoverMap.Clear();
                EnsurePileSegmentOptionsForCurrentGraph();

                // 杭体と杭区間の取得（境界チェック付き）
                var pileBody = InputModel.GetPileBodyByPileBodyRef(SelectedPileBodyRef);
                if (pileBody?.PileBodySegments == null || SelectedPileSegmentNo < 1 || SelectedPileSegmentNo > pileBody.PileBodySegments.Count)
                {
                    ConfigurePlot(WpfPlot, MyCrosshair, "CrosshairPositionText", "NMINT", "軸力(kN)", "曲げモーメント(kNm)");
                    WpfPlot.Refresh();
                    return;
                }

                var pileSection = pileBody.PileBodySegments[SelectedPileSegmentNo - 1].PileSection;
                if (pileSection == null)
                {
                    ConfigurePlot(WpfPlot, MyCrosshair, "CrosshairPositionText", "NMINT", "軸力(kN)", "曲げモーメント(kNm)");
                    WpfPlot.Refresh();
                    return;
                }

                // 共通ホバー詳細（NMINT: 杭体/区間/PileSection）
                string nmSectionDetails =
                    $"杭体: {SelectedPileBodyRef} / 入力杭区間 No: {SelectedPileSegmentNo}\n" +
                    $"杭種: {pileSection.PileBodyType}\n" +
                    $"断面種別: {pileSection.PileSectionType}\n" +
                    $"杭径 D: {pileSection.PileDiameter:F0} mm\n" +
                    $"杭断面: {pileSection.PileDescription}";

                // 性能グレードに応じた限界曲線の選択 (LimitStateRule。検定・計算書と同じ規則):
                //   グレードA: レベル1 損傷限界 (NikkenGreen) + レベル2 安全限界 (NikkenPaleRed)
                //   グレードS: レベル1 損傷限界 (NikkenGreen) + レベル2 損傷限界 (NikkenPaleRed)
                // 曲線の色はそれを照査に使うレベルの点の色にそろえる (レベル1 = 緑、レベル2 = 赤)。
                // 以前はグレードS でレベル2 の損傷限界だけを描いていて、レベル1 の点を検定 (レベル1 の曲線) と
                // 違う曲線と見比べることになっていた。
                var damageColor = ScottPlot.Color.FromARGB(unchecked((uint)(0xFF << 24 | (0x23 << 16) | (0x89 << 8) | 0x66))); // NikkenGreen #238966
                var ultimateColor = ScottPlot.Color.FromARGB(unchecked((uint)(0xFF << 24 | (0xE9 << 16) | (0x55 << 8) | 0x41))); // NikkenPaleRed #E95541

                var drawnNM = new List<(bool Dashed, List<double> N, List<double> M)>();
                void DrawNMCurve((List<double> N, List<double> M) curve, string legend, ScottPlot.Color color, bool dashed)
                {
                    if (!(curve.N?.Count > 0) || !(curve.M?.Count > 0)) return;
                    // 同じ曲線を 2 度描かない (低減前の損傷限界はレベルに依らない)
                    if (drawnNM.Any(d => d.Dashed == dashed && d.N.SequenceEqual(curve.N) && d.M.SequenceEqual(curve.M))) return;
                    drawnNM.Add((dashed, curve.N, curve.M));
                    var sc = WpfPlot.Plot.Add.ScatterLine(curve.N.ToArray(), curve.M.ToArray());
                    sc.LegendText = legend;
                    sc.LineStyle.Color = color;
                    if (dashed) sc.LineStyle.Pattern = LinePattern.Dashed;
                    _graphHoverMap[sc] = legend + "\n" + nmSectionDetails;
                }

                foreach (int curveLevel in new[] { 1, 2 })
                {
                    var assignment = LimitStateRule.For(SelectedSeismicGrade, curveLevel);
                    string label = ConcreteModelOptions.MapLimitStateText($"レベル{curveLevel} {LimitStateRule.Name(assignment.Limit)}");
                    var color = curveLevel == 1 ? damageColor : ultimateColor;
                    DrawNMCurve(pileSection.GetLimitNMCurve(true, assignment.Limit, assignment.DamageLevel), $"低減後{label}", color, dashed: false);
                    DrawNMCurve(pileSection.GetLimitNMCurve(false, assignment.Limit, assignment.DamageLevel), $"低減前{label}", color, dashed: true);
                }

                List<double> axialForceResultsVL = [];
                List<double> momentResultsVL = [];

                List<double> axialForceResultsLevel1 = [];
                List<double> momentResultsLevel1 = [];

                List<double> axialForceResultsLevel2 = [];
                List<double> momentResultsLevel2 = [];

                if (SelectedLoadCaseOption == "VL0" || SelectedLoadCaseOption == "VLadd" || SelectedLoadCaseOption == "VL")
                {
                    foreach (PileLayoutDataItem pileLayoutDataItem in GetSelectedPileLayouts())
                    {
                        if (PileBodyOrNote(pileLayoutDataItem)?.PileBodyRef != SelectedPileBodyRef)
                        {
                            continue;
                        }
                        LoadCase loadCase;
                        double axialForce;
                        if (SelectedLoadCaseOption == "VL0")
                        {
                            loadCase = InputModel.LoadCasesInput.LoadCaseVL0;
                            axialForce = pileLayoutDataItem.AxialForceVL0;
                        }
                        else if (SelectedLoadCaseOption == "VLadd")
                        {
                            loadCase = InputModel.LoadCasesInput.LoadCaseVLadd;
                            axialForce = pileLayoutDataItem.AxialForceVLAdditional;
                        }
                        else //if (SelectedLoadCaseOption == "VL")
                        {
                            loadCase = InputModel.LoadCasesInput.LoadCaseVL;
                            axialForce = pileLayoutDataItem.AxialForceVL;
                        }

                        axialForceResultsVL.Add(axialForce);
                        momentResultsVL.Add(0);

                        var scatterResult = WpfPlot.Plot.Add.Scatter(axialForceResultsVL.ToArray(), [.. momentResultsVL]);
                        scatterResult.LegendText = GetPileVLLegendText(loadCase, pileLayoutDataItem);
                        scatterResult.LineStyle.Width = 0;
                    }

                    ConfigurePlot(WpfPlot, MyCrosshair, "CrosshairPositionText", "MNINT", "軸力(kN)", "曲げモーメント(kNm)");
                    WpfPlot.Plot.ShowLegend();
                    WpfPlot.Refresh();
                }

                else
                {
                    foreach (PileLayoutDataItem pileLayoutDataItem in GetSelectedPileLayouts())
                    {
                        if (PileBodyOrNote(pileLayoutDataItem)?.PileBodyRef != SelectedPileBodyRef)
                        {
                            continue;
                        }

                        foreach (LoadCase loadCase in GetSelectedLoadCases())
                        {
                            foreach (LoadCombination loadCombination in GetSelectedLoadCombinations())
                            {
                                // 点の軸力は検定と同じ設計軸力 (未入力 (0) は常時軸力 VL。以前は図だけが N = 0 に点を打った)。
                                // 地震時軸力の分離入力では組合せごとに変わるので、組合せのループの中で求める
                                var axialForce = SeismicAxialForces.Design(InputModel, pileLayoutDataItem, loadCase.No, loadCase.Level, loadCombination).N;
                                foreach (var isLiquefaction in SelectedLiquefactionCases)
                                {
                                    // 解析結果がない場合はスキップ
                                    int lastStep = AnaModel.GetAnalysisLastStep(loadCase, loadCombination, isLiquefaction);
                                    if (lastStep < 0) continue;

                                    double moment = double.MinValue;
                                    double analysisFxi = 0; // 解析結果の軸力

                                    // PileBodySegmentループ
                                    bool isAllSegs = SelectedPileSegmentNo <= 0;
                                    var soilPile = InputModel.RequireSoilPile(pileLayoutDataItem);
                                    for (int i = 0; i < soilPile.PileBodySegments.Count; i++)
                                    {
                                        var pileBodySegment = soilPile.PileBodySegments[i];
                                        if (isAllSegs || pileBodySegment.No == SelectedPileSegmentNo)
                                        {
                                            // Beamsのnullチェックとインデックス範囲チェック
                                            if (pileLayoutDataItem.Beams != null && i < pileLayoutDataItem.Beams.Count)
                                            {
                                                var beamResult = pileLayoutDataItem.Beams[i]?.GetBeamResult(
                                                    AnaModel, loadCase, loadCombination, isLiquefaction);
                                                if (beamResult?.CumulativeForce != null
                                                    && beamResult.CumulativeForce.MabsMax > moment)
                                                {
                                                    // 最大を更新したときだけ軸力も取る。
                                                    // 別々に取ると、3 本目の要素の M と 7 本目の要素の N が
                                                    // 1 つの点になりうる。断面の検討として組にならない。
                                                    moment = beamResult.CumulativeForce.MabsMax;
                                                    analysisFxi = beamResult.CumulativeForce.Fxi;
                                                }
                                            }
                                        }
                                    }

                                    // 結果を持つ要素が 1 本も無ければ点を打たない。以前は M = double.MinValue の点が入り、軸が壊れた
                                    // (計算書の図・杭頭の図は以前から飛ばしている)
                                    if (moment == double.MinValue) continue;

                                    // 点の軸力は検定と同じ (入力値＋応力解析結果では解析と同じく杭頭の要素の軸力を足す。以前は最大モーメントの要素の Fxi だった)
                                    double plotAxialForce = EvaluationService.ResolveCheckAxialForce(InputModel, pileLayoutDataItem, loadCase.No, loadCase.Level, loadCombination,
                                        EvaluationService.PileHeadBeam(pileLayoutDataItem)?.GetBeamResult(AnaModel, loadCase, loadCombination, isLiquefaction)?.CumulativeForce?.Fxi).N;

                                    // セグメントループの外で結果を追加
                                    if (loadCase.Level == 1)
                                    {
                                        axialForceResultsLevel1.Add(plotAxialForce);
                                        momentResultsLevel1.Add(moment);
                                    }
                                    else if (loadCase.Level == 2)
                                    {
                                        axialForceResultsLevel2.Add(plotAxialForce);
                                        momentResultsLevel2.Add(moment);
                                    }
                                }
                            }
                        }
                    }

                    // 全杭分のデータを 2 系列（Level1/Level2）にまとめて一度だけ描画
                    // レベル1: NikkenGreen, レベル2: NikkenPaleRed
                    // 「現在の入力」基準では曲線と結果の点で断面が食い違うため、点は描かない
                    if (axialForceResultsLevel1.Count > 0 && ShowAnalysisOverlay)
                    {
                        var scatterResultLevel1 = WpfPlot.Plot.Add.Scatter(axialForceResultsLevel1.ToArray(), [.. momentResultsLevel1]);
                        scatterResultLevel1.LegendText = "レベル1地震時";
                        scatterResultLevel1.LineStyle.Width = 0;
                        scatterResultLevel1.MarkerStyle.FillColor = damageColor;       // NikkenGreen
                        scatterResultLevel1.MarkerStyle.OutlineColor = damageColor;
                        if (IsStressRangeEnvelopeVisible)
                            StressRangeEnvelope.AddTo(WpfPlot.Plot, axialForceResultsLevel1, momentResultsLevel1, damageColor, $"レベル1地震時 {StressRangeEnvelope.LegendSuffix}");
                    }
                    if (axialForceResultsLevel2.Count > 0 && ShowAnalysisOverlay)
                    {
                        var scatterResultLevel2 = WpfPlot.Plot.Add.Scatter(axialForceResultsLevel2.ToArray(), [.. momentResultsLevel2]);
                        scatterResultLevel2.LegendText = "レベル2地震時";
                        scatterResultLevel2.LineStyle.Width = 0;
                        scatterResultLevel2.MarkerStyle.FillColor = ultimateColor;     // NikkenPaleRed
                        scatterResultLevel2.MarkerStyle.OutlineColor = ultimateColor;
                        if (IsStressRangeEnvelopeVisible)
                            StressRangeEnvelope.AddTo(WpfPlot.Plot, axialForceResultsLevel2, momentResultsLevel2, ultimateColor, $"レベル2地震時 {StressRangeEnvelope.LegendSuffix}");
                    }

                    ConfigurePlot(WpfPlot, MyCrosshair, "CrosshairPositionText", "NMINT", "軸力(kN)", "曲げモーメント(kNm)");
                    WpfPlot.Plot.ShowLegend();
                    WpfPlot.Refresh();
                }
            }
            else if (SelectedGraphOption == "定着部NMINT")
            {
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = false;
                IsPileBodyOptionVisible = true;
                IsPileSegmentOptionVisible = false;
                IsLiquefactionOptionVisible = false;
                IsGridOptionVisible = false;
                IsStressRangeEnvelopeOptionVisible = true;

                WpfPlot.Plot.Clear();

                var pileBody = InputModel.GetPileBodyByPileBodyRef(SelectedPileBodyRef);
                if (pileBody?.PileTop == null ||
                    (pileBody.PileTopType?.Contains("鉄筋定着工法") != true &&
                     pileBody.PileTopType?.Contains("定着筋方式") != true))
                {
                    ConfigurePlot(WpfPlot, MyCrosshair, "CrosshairPositionText", "定着部NMINT", "軸力(kN)", "曲げモーメント(kNm)");
                    WpfPlot.Refresh();
                    return;
                }

                var pileTop = pileBody.PileTop;

                // 使用限界
                ScottPlot.Color serviceColor = default;
                if (pileTop.UnfactoredServiceNM.N?.Count > 0)
                {
                    var s = WpfPlot.Plot.Add.ScatterLine(
                        pileTop.UnfactoredServiceNM.N.ToArray(), pileTop.UnfactoredServiceNM.M.ToArray());
                    s.LegendText = ConcreteModelOptions.MapLimitStateText("使用限界");
                    serviceColor = s.LineStyle.Color;
                }

                // 損傷限界
                if (pileTop.UnfactoredDamageNM.N?.Count > 0)
                {
                    var s = WpfPlot.Plot.Add.ScatterLine(
                        pileTop.UnfactoredDamageNM.N.ToArray(), pileTop.UnfactoredDamageNM.M.ToArray());
                    s.LegendText = ConcreteModelOptions.MapLimitStateText("損傷限界");
                }

                // 安全限界
                if (pileTop.UnfactoredUltimateNM.N?.Count > 0)
                {
                    var s = WpfPlot.Plot.Add.ScatterLine(
                        pileTop.UnfactoredUltimateNM.N.ToArray(), pileTop.UnfactoredUltimateNM.M.ToArray());
                    s.LegendText = "安全限界";
                }

                // 解析結果プロット（杭頭N,M）
                List<double> axialForceResultsL1 = [];
                List<double> momentResultsL1 = [];
                List<double> axialForceResultsL2 = [];
                List<double> momentResultsL2 = [];

                foreach (PileLayoutDataItem pileLayoutDataItem in GetSelectedPileLayouts())
                {
                    if (PileBodyOrNote(pileLayoutDataItem)?.PileBodyRef != SelectedPileBodyRef)
                        continue;

                    foreach (LoadCase loadCase in GetSelectedLoadCases())
                    {
                        foreach (LoadCombination loadCombination in GetSelectedLoadCombinations())
                        {
                            // 点の軸力は検定と同じ設計軸力 (未入力 (0) は常時軸力 VL。以前は図だけが N = 0 に点を打った)。
                            // 地震時軸力の分離入力では組合せごとに変わるので、組合せのループの中で求める
                            var axialForce = SeismicAxialForces.Design(InputModel, pileLayoutDataItem, loadCase.No, loadCase.Level, loadCombination).N;
                            foreach (var isLiquefaction in SelectedLiquefactionCases)
                            {
                                int lastStep = AnaModel.GetAnalysisLastStep(loadCase, loadCombination, isLiquefaction);
                                if (lastStep < 0) continue;

                                double moment = double.MinValue;
                                double analysisFxi = 0;

                                // 杭頭（最上端要素の上端）の応力を取得
                                if (pileLayoutDataItem.Beams != null && pileLayoutDataItem.Beams.Count > 0)
                                {
                                    var beamResult = pileLayoutDataItem.Beams[0]?.GetBeamResult(
                                        AnaModel, loadCase, loadCombination, isLiquefaction);
                                    if (beamResult?.CumulativeForce != null)
                                    {
                                        moment = beamResult.CumulativeForce.MabsMax;
                                        analysisFxi = beamResult.CumulativeForce.Fxi;
                                    }
                                }

                                if (moment <= double.MinValue) continue;

                                // 点の軸力は検定と同じ (入力値＋応力解析結果では解析と同じく杭頭の要素の軸力を足す。以前は最大モーメントの要素の Fxi だった)
                                double plotAxialForce = EvaluationService.ResolveCheckAxialForce(InputModel, pileLayoutDataItem, loadCase.No, loadCase.Level, loadCombination,
                                    EvaluationService.PileHeadBeam(pileLayoutDataItem)?.GetBeamResult(AnaModel, loadCase, loadCombination, isLiquefaction)?.CumulativeForce?.Fxi).N;

                                if (loadCase.Level == 1)
                                {
                                    axialForceResultsL1.Add(plotAxialForce);
                                    momentResultsL1.Add(moment);
                                }
                                else if (loadCase.Level == 2)
                                {
                                    axialForceResultsL2.Add(plotAxialForce);
                                    momentResultsL2.Add(moment);
                                }
                            }
                        }
                    }
                }

                if (axialForceResultsL1.Count > 0 && ShowAnalysisOverlay)
                {
                    var sc = WpfPlot.Plot.Add.Scatter(axialForceResultsL1.ToArray(), momentResultsL1.ToArray());
                    sc.LegendText = "レベル1地震時";
                    sc.LineStyle.Width = 0;
                    if (IsStressRangeEnvelopeVisible)
                        StressRangeEnvelope.AddTo(WpfPlot.Plot, axialForceResultsL1, momentResultsL1, sc.MarkerStyle.FillColor, $"レベル1地震時 {StressRangeEnvelope.LegendSuffix}");
                }
                if (axialForceResultsL2.Count > 0 && ShowAnalysisOverlay)
                {
                    var sc = WpfPlot.Plot.Add.Scatter(axialForceResultsL2.ToArray(), momentResultsL2.ToArray());
                    sc.LegendText = "レベル2地震時";
                    sc.LineStyle.Width = 0;
                    if (IsStressRangeEnvelopeVisible)
                        StressRangeEnvelope.AddTo(WpfPlot.Plot, axialForceResultsL2, momentResultsL2, sc.MarkerStyle.FillColor, $"レベル2地震時 {StressRangeEnvelope.LegendSuffix}");
                }

                ConfigurePlot(WpfPlot, MyCrosshair, "CrosshairPositionText", "定着部NMINT", "軸力(kN)", "曲げモーメント(kNm)");
                WpfPlot.Plot.ShowLegend();
                WpfPlot.Refresh();
            }
            else if (SelectedGraphOption.StartsWith("QNINT"))
            {
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = false;
                IsPileBodyOptionVisible = true;
                IsPileSegmentOptionVisible = true;
                IsLiquefactionOptionVisible = false;
                IsGridOptionVisible = false;
                IsMonQdSliderVisible = true;
                IsSeismicGradeOptionVisible = true;

                WpfPlot.Plot.Clear();
                _graphHoverMap.Clear();
                EnsurePileSegmentOptionsForCurrentGraph();

                var pileBody = InputModel.GetPileBodyByPileBodyRef(SelectedPileBodyRef);
                if (pileBody?.PileBodySegments == null || SelectedPileSegmentNo < 1 || SelectedPileSegmentNo > pileBody.PileBodySegments.Count)
                {
                    ConfigurePlot(WpfPlot, MyCrosshair, "CrosshairPositionText", "QNINT", "軸力(kN)", "せん断力(kN)");
                    WpfPlot.Refresh();
                    return;
                }

                var pileSection = pileBody.PileBodySegments[SelectedPileSegmentNo - 1].PileSection;
                if (pileSection == null)
                {
                    ConfigurePlot(WpfPlot, MyCrosshair, "CrosshairPositionText", "QNINT", "軸力(kN)", "せん断力(kN)");
                    WpfPlot.Refresh();
                    return;
                }

                // 共通ホバー詳細（QNINT: 杭体/区間/PileSection/MonQd）
                string qnSectionDetails =
                    $"杭体: {SelectedPileBodyRef} / 入力杭区間 No: {SelectedPileSegmentNo}\n" +
                    $"杭種: {pileSection.PileBodyType}\n" +
                    $"断面種別: {pileSection.PileSectionType}\n" +
                    $"杭径 D: {pileSection.PileDiameter:F0} mm\n" +
                    $"杭断面: {pileSection.PileDescription}\n" +
                    $"M/(Q·d): {MonQd:N2}";

                // 性能グレードに応じた限界曲線の選択（NMINT と同じ規則: LimitStateRule）
                // 損傷限界はレベル別に再計算。曲線の取り出しは PileSection.GetLimitNQCurve に一本化してある
                // (鋼管杭のように MonQd 別の再計算ができない断面へのフォールバックも中にある)。

                // 限界ごとの色: 損傷=NikkenGreen, 安全=NikkenPaleRed
                var qnDamageColor = ScottPlot.Color.FromARGB(unchecked((uint)(0xFF << 24 | (0x23 << 16) | (0x89 << 8) | 0x66))); // NikkenGreen #238966
                var qnUltimateColor = ScottPlot.Color.FromARGB(unchecked((uint)(0xFF << 24 | (0xE9 << 16) | (0x55 << 8) | 0x41))); // NikkenPaleRed #E95541

                var drawnQN = new List<(bool Dashed, List<double> N, List<double> Q)>();
                void DrawQNCurve((List<double> N, List<double> Q) curve, string legend, ScottPlot.Color color, bool dashed)
                {
                    if (!(curve.N?.Count > 0) || !(curve.Q?.Count > 0)) return;
                    // 同じ曲線を 2 度描かない (低減前の損傷限界はレベルに依らない)
                    if (drawnQN.Any(d => d.Dashed == dashed && d.N.SequenceEqual(curve.N) && d.Q.SequenceEqual(curve.Q))) return;
                    drawnQN.Add((dashed, curve.N, curve.Q));
                    var sc = WpfPlot.Plot.Add.ScatterLine(curve.N.ToArray(), curve.Q.ToArray());
                    sc.LegendText = legend;
                    if (dashed) sc.LineStyle.Pattern = LinePattern.Dashed;
                    sc.LineStyle.Color = color;
                    _graphHoverMap[sc] = legend + "\n" + qnSectionDetails;
                }
                void DrawQNCurvePair(
                    (List<double> N, List<double> Q) factored,
                    (List<double> N, List<double> Q) unfactored,
                    string label,
                    ScottPlot.Color color)
                {
                    DrawQNCurve(factored, $"低減後{label}", color, dashed: false);
                    DrawQNCurve(unfactored, $"低減前{label}", color, dashed: true);
                }

                // PHC・PRC のせん断耐力は「斜めひび割れ」と「縦ひび割れ」の 2 式の小さい方で決まる。
                // どちらが効いているか分かるよう、内訳を点線で重ねる（β 低減前なので、
                // 2 本の小さい方が「低減前」の破線に一致する）。対象外の杭種では空。
                var shearComponents = pileSection.ComputeQNShearComponents(MonQd);

                void DrawQNShearComponents(string limitState, ScottPlot.Color color)
                {
                    foreach (var c in shearComponents.Where(x => x.LimitState == limitState))
                    {
                        if (!(c.N?.Count > 0) || !(c.Q?.Count > 0)) continue;
                        var sc = WpfPlot.Plot.Add.ScatterLine(c.N.ToArray(), c.Q.ToArray());
                        sc.LegendText = $"低減前{limitState}（{c.Mode}）";
                        sc.LineStyle.Pattern = LinePattern.Dotted;
                        sc.LineStyle.Color = color.WithAlpha(0.55);
                        sc.LineStyle.Width = 1;
                        _graphHoverMap[sc] = $"低減前{limitState}の内訳: {c.Mode}" + Environment.NewLine
                                             + "2 式の小さい方が採用値です。" + Environment.NewLine + qnSectionDetails;
                    }
                }

                // レベル1・2 それぞれで照査する限界状態の曲線を描く (グレードA: レベル1 損傷 + レベル2 安全、
                // グレードS: レベル1 損傷 + レベル2 損傷)。色は照査に使うレベルの点の色 (レベル1 = 緑、レベル2 = 赤)。
                // 以前はグレードS でレベル2 の損傷限界だけを描き、レベル1 の点を検定と違う曲線と見比べることになっていた
                var drawnComponentLimits = new HashSet<SectionLimitState>();
                foreach (int curveLevel in new[] { 1, 2 })
                {
                    var assignment = LimitStateRule.For(SelectedSeismicGrade, curveLevel);
                    string label = ConcreteModelOptions.MapLimitStateText($"レベル{curveLevel} {LimitStateRule.Name(assignment.Limit)}");
                    var color = curveLevel == 1 ? qnDamageColor : qnUltimateColor;
                    DrawQNCurvePair(
                        pileSection.GetLimitNQCurve(true, assignment.Limit, assignment.DamageLevel, MonQd),
                        pileSection.GetLimitNQCurve(false, assignment.Limit, assignment.DamageLevel, MonQd),
                        label, color);
                    // 内訳 (低減前) はレベルに依らないので限界状態ごとに 1 度だけ
                    if (drawnComponentLimits.Add(assignment.Limit))
                        DrawQNShearComponents(LimitStateRule.Name(assignment.Limit), color);
                }

                // 解析結果プロット
                List<double> axialForceResultsLevel1Q = [];
                List<double> shearResultsLevel1 = [];
                List<double> axialForceResultsLevel2Q = [];
                List<double> shearResultsLevel2 = [];

                if (SelectedLoadCaseOption == "VL0" || SelectedLoadCaseOption == "VLadd" || SelectedLoadCaseOption == "VL")
                {
                    // 常時荷重: せん断力=0
                    foreach (PileLayoutDataItem pileLayoutDataItem in GetSelectedPileLayouts())
                    {
                        if (PileBodyOrNote(pileLayoutDataItem)?.PileBodyRef != SelectedPileBodyRef)
                            continue;

                        double axialForce = SelectedLoadCaseOption == "VL0" ? pileLayoutDataItem.AxialForceVL0
                            : SelectedLoadCaseOption == "VLadd" ? pileLayoutDataItem.AxialForceVLAdditional
                            : pileLayoutDataItem.AxialForceVL;

                        var scatter = WpfPlot.Plot.Add.Scatter([axialForce], new double[] { 0.0 });
                        scatter.LegendText = $"P{pileLayoutDataItem.PileNo}";
                        scatter.LineStyle.Width = 0;
                    }

                    ConfigurePlot(WpfPlot, MyCrosshair, "CrosshairPositionText", "QNINT", "軸力(kN)", "せん断力(kN)");
                    WpfPlot.Plot.ShowLegend();
                    WpfPlot.Refresh();
                }
                else
                {
                    double globalMaxM = 0, globalMaxQ = 0;

                    foreach (PileLayoutDataItem pileLayoutDataItem in GetSelectedPileLayouts())
                    {
                        if (PileBodyOrNote(pileLayoutDataItem)?.PileBodyRef != SelectedPileBodyRef)
                            continue;

                        foreach (LoadCase loadCase in GetSelectedLoadCases())
                        {
                            foreach (LoadCombination loadCombination in GetSelectedLoadCombinations())
                            {
                                // 点の軸力は検定と同じ設計軸力 (未入力 (0) は常時軸力 VL。以前は図だけが N = 0 に点を打った)。
                                // 地震時軸力の分離入力では組合せごとに変わるので、組合せのループの中で求める
                                var axialForce = SeismicAxialForces.Design(InputModel, pileLayoutDataItem, loadCase.No, loadCase.Level, loadCombination).N;
                                foreach (var isLiquefaction in SelectedLiquefactionCases)
                                {
                                    int lastStep = AnaModel.GetAnalysisLastStep(loadCase, loadCombination, isLiquefaction);
                                    if (lastStep < 0) continue;

                                    double shear = double.MinValue;
                                    double analysisFxi = 0; // 解析結果の軸力

                                    bool isAllSegsQ = SelectedPileSegmentNo <= 0;
                                    var soilPile = InputModel.RequireSoilPile(pileLayoutDataItem);
                                    for (int i = 0; i < soilPile.PileBodySegments.Count; i++)
                                    {
                                        var pileBodySegment = soilPile.PileBodySegments[i];
                                        if (isAllSegsQ || pileBodySegment.No == SelectedPileSegmentNo)
                                        {
                                            if (pileLayoutDataItem.Beams != null && i < pileLayoutDataItem.Beams.Count)
                                            {
                                                var beamResult = pileLayoutDataItem.Beams[i]?.GetBeamResult(
                                                    AnaModel, loadCase, loadCombination, isLiquefaction);
                                                if (beamResult?.CumulativeForce != null
                                                    && beamResult.CumulativeForce.FabsMax > shear)
                                                {
                                                    // 最大を更新したときだけ軸力も取る。
                                                    // 別々に取ると、3 本目の要素の Q と 7 本目の要素の N が
                                                    // 1 つの点になりうる。断面の検討として組にならない。
                                                    shear = beamResult.CumulativeForce.FabsMax;
                                                    analysisFxi = beamResult.CumulativeForce.Fxi;
                                                }
                                            }
                                        }
                                    }

                                    // 結果を持つ要素が 1 本も無ければ点を打たない (N-M 図と同じ。以前は Q = double.MinValue の点が入った)
                                    if (shear == double.MinValue) continue;

                                    // 横軸は NMINT と同じ扱いにする。同じ杭・同じケースなのに
                                    // 図によって軸力が違うと、2 つの図を並べて読めない。
                                    // 点の軸力は検定と同じ (入力値＋応力解析結果では解析と同じく杭頭の要素の軸力を足す。以前は最大モーメントの要素の Fxi だった)
                                    double plotAxialForceQ = EvaluationService.ResolveCheckAxialForce(InputModel, pileLayoutDataItem, loadCase.No, loadCase.Level, loadCombination,
                                        EvaluationService.PileHeadBeam(pileLayoutDataItem)?.GetBeamResult(AnaModel, loadCase, loadCombination, isLiquefaction)?.CumulativeForce?.Fxi).N;

                                    if (loadCase.Level == 1)
                                    {
                                        axialForceResultsLevel1Q.Add(plotAxialForceQ);
                                        shearResultsLevel1.Add(shear);
                                    }
                                    else if (loadCase.Level == 2)
                                    {
                                        axialForceResultsLevel2Q.Add(plotAxialForceQ);
                                        shearResultsLevel2.Add(shear);
                                    }
                                }
                            }
                        }

                        // 該当杭体全 beam の最大 M / Q を集計（MonQd 算定用）
                        if (pileLayoutDataItem.Beams != null)
                        {
                            foreach (var b in pileLayoutDataItem.Beams)
                            {
                                foreach (var br in b.BeamResults)
                                {
                                    if (br.CumulativeForce == null) continue;
                                    globalMaxM = Math.Max(globalMaxM, br.CumulativeForce.MabsMax);
                                    globalMaxQ = Math.Max(globalMaxQ, br.CumulativeForce.FabsMax);
                                }
                            }
                        }
                    }

                    // 全杭分のデータを 2 系列（Level1/Level2）にまとめて一度だけ描画
                    // レベル1: NikkenGreen, レベル2: NikkenPaleRed
                    if (axialForceResultsLevel1Q.Count > 0 && ShowAnalysisOverlay)
                    {
                        var scatterLevel1 = WpfPlot.Plot.Add.Scatter(axialForceResultsLevel1Q.ToArray(), [.. shearResultsLevel1]);
                        scatterLevel1.LegendText = "レベル1地震時";
                        scatterLevel1.LineStyle.Width = 0;
                        scatterLevel1.MarkerStyle.FillColor = qnDamageColor;
                        scatterLevel1.MarkerStyle.OutlineColor = qnDamageColor;
                    }
                    if (axialForceResultsLevel2Q.Count > 0 && ShowAnalysisOverlay)
                    {
                        var scatterLevel2 = WpfPlot.Plot.Add.Scatter(axialForceResultsLevel2Q.ToArray(), [.. shearResultsLevel2]);
                        scatterLevel2.LegendText = "レベル2地震時";
                        scatterLevel2.LineStyle.Width = 0;
                        scatterLevel2.MarkerStyle.FillColor = qnUltimateColor;
                        scatterLevel2.MarkerStyle.OutlineColor = qnUltimateColor;
                    }

                    // MonQd 参照値
                    double maxMonQd = 0;
                    double d = pileSection.EffectiveDepth; // [mm]
                    if (d > 0 && globalMaxQ > 0)
                        maxMonQd = (globalMaxM * 1e6) / (globalMaxQ * 1e3 * d);
                    MonQdReference = maxMonQd > 0 ? $"解析結果最大値: {maxMonQd:N2}" : "";

                    ConfigurePlot(WpfPlot, MyCrosshair, "CrosshairPositionText", "QNINT", "軸力(kN)", "せん断力(kN)");
                    WpfPlot.Plot.ShowLegend();
                    WpfPlot.Refresh();
                }
            }
            else if (SelectedGraphOption == "杭変位応力")
            {
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = true;
                IsPileBodyOptionVisible = false;
                IsPileSegmentOptionVisible = false;
                IsLiquefactionOptionVisible = true;
                IsGridOptionVisible = false;
                IsLimitStateOptionVisible = true;

                // ホバーポップアップ用マップをクリア（3 パネル共通）
                _graphHoverMap.Clear();

                try { DrawPileDisp(WpfPlot1, MyCrosshair1, "CrosshairPositionText1", "UH", "mm"); }
                catch (Exception ex) { Serilog.Log.Debug($"[杭変位応力/Disp] {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}"); GraphErrorMessage = $"変位グラフ描画エラー: {ex.Message}"; }
                try { DrawPileForce(WpfPlot2, MyCrosshair2, "CrosshairPositionText2", "F", "kN"); }
                catch (Exception ex) { Serilog.Log.Debug($"[杭変位応力/Force] {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}"); GraphErrorMessage = $"せん断力グラフ描画エラー: {ex.Message}"; }
                try { DrawPileForce(WpfPlot3, MyCrosshair3, "CrosshairPositionText3", "M", "kNm"); }
                catch (Exception ex) { Serilog.Log.Debug($"[杭変位応力/Moment] {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}"); GraphErrorMessage = $"曲げモーメントグラフ描画エラー: {ex.Message}"; }

            }
            else if (SelectedGraphOption == "荷重沈下曲線")
            {
                IsLoadCaseOptionVisible = false;
                IsLoadCombinationOptionVisible = false;
                IsPileOptionVisible = true;
                IsPileBodyOptionVisible = false;
                IsPileSegmentOptionVisible = false;
                IsLiquefactionOptionVisible = false;
                IsGridOptionVisible = false;

                DrawLoadSettlementCurve();
            }
            else if (SelectedGraphOption == "沈下 単杭" ||
                SelectedGraphOption == "沈下 群杭" ||
                SelectedGraphOption == "沈下 単杭+群杭" ||
                SelectedGraphOption == "沈下 基礎梁考慮単杭" ||
                SelectedGraphOption == "沈下 基礎梁考慮単杭+群杭" ||
                SelectedGraphOption == SettlementTypeNames.GraphGroupWithBeam ||
                SelectedGraphOption == "沈下 杭矩形(基礎梁考慮)")
            {
                if (GridOptions.Count == 0)
                {
                    PileDesign.Services.MessageService.Show("沈下グラフを描くには、杭心を通る通り心を定義してください");
                }

                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = false;
                IsPileOptionVisible = false;
                IsPileBodyOptionVisible = false;
                IsPileSegmentOptionVisible = false;
                IsLiquefactionOptionVisible = false;
                IsGridOptionVisible = true;


                foreach (var gridItem in InputModel.GridXItems) // Y軸平行通り心
                {
                    var gridID = (gridItem.Name + "(X=" + $"{gridItem.Coord:N1}" + ")");
                    if (SelectedGridOption == gridID)
                    {
                        DrawSettlement(gridItem, "X");
                    }
                }
                foreach (var gridItem in InputModel.GridYItems) // X軸平行通り心
                {
                    var gridID = (gridItem.Name + "(Y=" + $"{gridItem.Coord:N1}" + ")");
                    if (SelectedGridOption == gridID)
                    {
                        DrawSettlement(gridItem, "Y");
                    }
                }
            }

            else if (SelectedGraphOption.StartsWith("杭頭M-θ"))
            {
                // 杭頭M-θ: 任意の荷重ケース、任意の杭の杭頭M-θ曲線を描画（最終ステップマーカー付き）
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = true;
                IsPileBodyOptionVisible = false;
                IsPileSegmentOptionVisible = false;
                IsLiquefactionOptionVisible = true;
                IsGridOptionVisible = false;

                DrawMThetaCurvesWithMarker(WpfPlot, MyCrosshair, "CrosshairPositionText");
            }
            else if (SelectedGraphOption == "FTPileM-θ" || SelectedGraphOption == "キャプテンパイルM-θ")
            {
                // FT-Pile / キャプテンパイル M-θ: N値ごとの曲線群 + 最終ステップマーカー
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = true;
                IsPileBodyOptionVisible = true;
                IsPileSegmentOptionVisible = false;
                IsLiquefactionOptionVisible = true;
                IsGridOptionVisible = false;

                DrawPileHeadTypeMTheta(WpfPlot, MyCrosshair, "CrosshairPositionText");
            }
            else if (SelectedGraphOption == "杭体M-φ" || SelectedGraphOption == "杭体EI-φ")
            {
                // 杭体M-φ / EI-φ: 任意の荷重ケース、任意の杭、任意の要素のM-φ曲線を描画
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = true;
                IsPileBodyOptionVisible = true;
                IsPileSegmentOptionVisible = true;
                IsLiquefactionOptionVisible = true;
                IsGridOptionVisible = false;

                EnsurePileSegmentOptionsForCurrentGraph();
                DrawMPhiCurves(WpfPlot, MyCrosshair, "CrosshairPositionText");
            }
            else if (SelectedGraphOption == "杭周地盤変位反力")
            {
                // 水平地盤反力: 深さ-相対変位、深さ-水平地盤反力、深さ-ばね割線剛性の3パネル描画
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = true;
                IsPileBodyOptionVisible = false;
                IsPileSegmentOptionVisible = false;
                IsLiquefactionOptionVisible = true;
                IsGridOptionVisible = false;

                // ホバーポップアップ用マップをクリア（3 パネル共通）
                _graphHoverMap.Clear();

                DrawHorizontalSoilReaction(WpfPlot1, MyCrosshair1, "CrosshairPositionText1", "RelativeDisp", "mm");
                // 案 C (v2): IsDistributedMode で単位表示を切替
                //   OFF: 総反力 [kN] / 総剛性 [kN/m]
                //   ON : 反力度 [kN/m²] (L, B で除算) / 反力係数 [kN/m³]
                string reactionUnit = IsDistributedMode ? "kN/m²" : "kN";
                string stiffnessUnit = IsDistributedMode ? "kN/m³" : "kN/m";
                DrawHorizontalSoilReaction(WpfPlot2, MyCrosshair2, "CrosshairPositionText2", "Reaction", reactionUnit);
                DrawHorizontalSoilReaction(WpfPlot3, MyCrosshair3, "CrosshairPositionText3", "SecantStiffness", stiffnessUnit);
            }
            else if (SelectedGraphOption == "水平地盤反力度p-y")
            {
                // 水平地盤反力度p-y: 各要素の理論P-y曲線 + 最終ステップマーカー
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = true;
                IsPileBodyOptionVisible = false;
                IsPileSegmentOptionVisible = true;
                IsLiquefactionOptionVisible = true;
                IsGridOptionVisible = false;

                // 杭区間オプションを杭要素分割後のセグメント数に更新
                EnsurePileSegmentOptionsForCurrentGraph();

                DrawPyCurvesWithMarker(WpfPlot, MyCrosshair, "CrosshairPositionText");
            }
            else if (SelectedGraphOption == "土圧合力ばね")
            {
                // 土圧合力ばね: 1パネルに最上点・最下点の2系列を描画
                IsLoadCaseOptionVisible = true;
                IsLoadCombinationOptionVisible = true;
                IsPileOptionVisible = false;
                IsPileBodyOptionVisible = false;
                IsPileSegmentOptionVisible = false;
                IsLiquefactionOptionVisible = true;
                IsGridOptionVisible = false;

                DrawDoatsuGoryokuBane(WpfPlot, MyCrosshair, "CrosshairPositionText");
            }
            // レジェンド描画
            UpdateLegendVisibility();

        }





        // 杭レジェンドテキスト取得メソッド
        private static string GetPileVLLegendText(LoadCase loadCase, PileLayoutDataItem pileLayoutDataItem)
        {
            return loadCase.LoadName + "|" + pileLayoutDataItem.No;
        }

        // 杭レジェンドテキスト取得メソッド
        private static string GetPileLegendText(LoadCase loadCase, LoadCombination loadCombination, bool isLiquefaction, PileLayoutDataItem pileLayoutDataItem)
        {
            // 組合せは番号と係数で示す (以前は番号だけで、どの α・β の組か分からなかった)
            return $"杭{pileLayoutDataItem.No}|{loadCase.LoadName}|{loadCombination.DisplayLabel}|{LiquefactionLegendText(isLiquefaction)}";
        }

        // 一般レジェンド取得メソッド
        private static string GetGeneralLegendText(LoadCase loadCase, LoadCombination loadCombination, bool isLiquefaction)
        {
            // 同名ケース（LoadAngle 違い）を区別するため角度を付記
            // 組合せは番号と係数で示す (LoadCombination.DisplayLabel)
            return $"{loadCase.LoadName}@{loadCase.LoadAngle:F0}°|{loadCombination.DisplayLabel}|{LiquefactionLegendText(isLiquefaction)}";
        }

        /// <summary>凡例の液状化の書き方 (以前は「LIQ:True」)。</summary>
        internal static string LiquefactionLegendText(bool isLiquefaction) => isLiquefaction ? "液状化考慮" : "液状化非考慮";

        /// <summary>
        /// 慣性力作用点荷重変形関係グラフで、ケースごと（同一 LoadCase/Combination/Liq）に共通の色を返す。
        /// 3 系列（作用点荷重 / 杭地盤ばね反力 / 土圧合力ばね反力）を同色にして線種で区別するのに使用。
        /// </summary>
        private static ScottPlot.Color GetCaseColor(int caseIndex)
        {
            // 視認性の高い定番パレット。ケースが多い場合はインデックスで循環
            var palette = new ScottPlot.Color[]
            {
                ScottPlot.Color.FromHex("#1F77B4"), // 青
                ScottPlot.Color.FromHex("#D62728"), // 赤
                ScottPlot.Color.FromHex("#2CA02C"), // 緑
                ScottPlot.Color.FromHex("#FF7F0E"), // 橙
                ScottPlot.Color.FromHex("#9467BD"), // 紫
                ScottPlot.Color.FromHex("#8C564B"), // 茶
                ScottPlot.Color.FromHex("#E377C2"), // ピンク
                ScottPlot.Color.FromHex("#17BECF"), // シアン
            };
            int idx = ((caseIndex % palette.Length) + palette.Length) % palette.Length;
            return palette[idx];
        }


        // 沈下傾斜レジェンド取得メソッド
        // ys は mm、xs は m のため、Δy/Δx (mm/m) はそのまま「rad × 1/1000」の表記値に一致する。
        private static string GetSettlementAngleLegendText(double angle)
        {
            return $"傾斜角{angle:N1}/1000";
        }

        /// <summary>
        /// 基礎梁考慮鉛直解析結果から指定杭の沈下量を取得する。結果が無ければ NaN (グラフは描かずに凡例に理由を書く)。
        /// 以前は、ケースが見つからなければ先頭 (常時) の結果を、杭が見つからなければ 0 を返していた
        /// (地震時のケースに常時の沈下を描く・沈下していない杭に見える。2026-11-04 外部レビュー)。
        /// </summary>
        private double GetVBSettlement(int pileNo, string loadCaseName)
        {
            var vbResults = _mainWindowViewModel.VerticalBeamCaseResults;
            if (vbResults == null || vbResults.Count == 0) return double.NaN;

            // 荷重ケースで結果を探す。結果が持つ荷重ケース・組合せ (ResultCaseIdentity。以前の結果は見出しから読む) で照合し、
            // 分離入力では選んでいる組合せのものを選ぶ (SeismicCaseLabels)。
            // 以前は見出しを丸ごとケース名と比べていて、地震時のケースは一致せず、いつも先頭 (常時) の結果を使っていた
            var input = _mainWindowViewModel.CurrentInputModel;
            var keys = vbResults.Select(c => SeismicCaseLabels.KeyOf(c.LoadCaseName, c.CaseKey)).ToList();
            int picked = SeismicCaseLabels.Pick(keys, i => SeismicCaseLabels.RefersTo(keys[i], input, loadCaseName),
                _mainWindowViewModel.SelectedCombinationRepresentative());
            if (picked < 0) return double.NaN;
            var caseResult = vbResults[picked];

            if (caseResult.PileResults == null) return double.NaN;
            foreach (var pr in caseResult.PileResults)
            {
                if (pr.PileNo == pileNo)
                    return pr.Settlement_mm;
            }
            return double.NaN;
        }

        /// <summary>
        /// 群杭沈下（基礎梁あり）の記録から指定杭の単杭沈下＋群杭沈下 (mm) を取得 (グラフ「沈下 単杭＋群杭（基礎梁あり）」)。
        /// 荷重ケース名で記録を選ぶ。記録が無い・記録にその杭が無ければ NaN (描かない。以前は 0)。
        /// 組み方は PileSettlementComposition (検定・画面の「単杭＋群杭（基礎梁あり）」と同じ)。単杭沈下を含めて解いた記録は
        /// 記録の単杭沈下と群杭沈下の和、以前の版の解き方の記録は柱軸力での単杭沈下と記録の群杭沈下の和。
        /// 以前は杭頭の沈下を記録から読み、以前の版の記録では群杭ぶんだけを「単杭＋群杭」として描いていた。
        /// </summary>
        private double GetBeamAwareCaseSettlement(PileLayoutDataItem pile, string loadCaseName)
        {
            var rec = ResolveBeamAwareCaseRecord(loadCaseName);
            if (rec == null) return double.NaN;
            return PileSettlementComposition.Compose(InputModel, pile, rec, includeGroup: true, loadCaseName).Total_mm ?? double.NaN;
        }

        /// <summary>
        /// グラフの群杭沈下の記録。「沈下 群杭（基礎梁あり）」は基礎梁ありの記録、ほかは基礎梁なしの記録で、
        /// どちらもグラフで選んでいる荷重ケースのもの (無ければ null。基礎梁なしの記録は常時だけ)。
        /// 以前はメイン画面のリボンの「群杭沈下」で表示中の記録を使い、基礎梁ありを表示中だと
        /// 「群杭（基礎梁なし）」のグラフに基礎梁ありの記録を描いていた。
        /// </summary>
        private GroupSettlementCaseRecord? GroupRecordForCurrentOption()
            => SelectedGraphOption is SettlementTypeNames.GraphGroupWithBeam or "沈下 杭矩形(基礎梁考慮)"
                ? ResolveBeamAwareCaseRecord(SelectedLoadCaseOption)
                : PileSettlementComposition.RecordFor(InputModel, SelectedLoadCaseOption, beamAware: false,
                    _mainWindowViewModel.SelectedCombinationRepresentative());

        /// <summary>
        /// SelectedGraphOption に応じた地盤沈下コンタ用のグリッドデータを返す。
        /// 個別矩形（基礎梁考慮）が選ばれている場合は、対応する CaseRecord の SettlementGridData を返す。
        /// </summary>
        private IEnumerable<SettlementGridDataItem> GetSettlementGridForCurrentOption()
        {
            // 選んでいるケースの記録が無ければ地盤の線も描かない (以前はアクティブなケースの地盤沈下に戻っていた)。
            // 基礎梁なしのグラフも基礎梁なしの記録の地盤沈下 (以前は表示中の記録で、基礎梁ありのこともあった)
            return GroupRecordForCurrentOption()?.SettlementGridData ?? [];
        }

        /// <summary>
        /// 荷重ケース名から基礎梁考慮 CaseRecord を解決する。完全一致 → 末尾一致 (": <name>")。
        /// ケース名を指定して見つからなければ null (結果なし)。以前はアクティブなケース → 最初のケースに戻り、
        /// 選んでいないケースの沈下を黙って描いていた。ケース名が空のときだけアクティブなケース → 最初のケース。
        /// </summary>
        private GroupSettlementCaseRecord ResolveBeamAwareCaseRecord(string loadCaseName)
        {
            var pgs = _mainWindowViewModel.CurrentInputModel?.PileGroupSettlement;
            if (pgs?.CaseRecords == null) return null;
            var beamAware = pgs.CaseRecords.Where(r => r.IsBeamAware).ToList();
            if (beamAware.Count == 0) return null;

            if (!string.IsNullOrEmpty(loadCaseName))
            {
                // 記録が持つ荷重ケース・組合せで照合する。分離入力では組合せごとに並ぶので、選んでいる組合せ (代表に読み替え) のもの
                var input = _mainWindowViewModel.CurrentInputModel;
                var keys = beamAware.Select(r => SeismicCaseLabels.KeyOf(r.LoadCaseName, r.CaseKey)).ToList();
                int picked = SeismicCaseLabels.Pick(keys, i => SeismicCaseLabels.RefersTo(keys[i], input, loadCaseName),
                    _mainWindowViewModel.SelectedCombinationRepresentative());
                return picked >= 0 ? beamAware[picked] : null;
            }

            int idx = pgs.ActiveCaseIndex;
            if (idx >= 0 && idx < pgs.CaseRecords.Count && pgs.CaseRecords[idx].IsBeamAware)
                return pgs.CaseRecords[idx];

            return beamAware[0];
        }

        /// <summary>
        /// NM/NQ曲線から指定軸力Nに対応する値（M or Q）を線形補間で取得
        /// </summary>
        private static double InterpolateLimitValue(List<double> nValues, List<double> mOrQValues, double targetN)
        {
            if (nValues == null || mOrQValues == null || nValues.Count == 0 || nValues.Count != mOrQValues.Count)
                return double.NaN;

            // N値の範囲外チェック
            double minN = nValues.Min();
            double maxN = nValues.Max();

            if (targetN <= minN) return mOrQValues[nValues.IndexOf(minN)];
            if (targetN >= maxN) return mOrQValues[nValues.IndexOf(maxN)];

            // N値でソートされたインデックスを作成
            var sortedIndices = nValues.Select((n, i) => new { N = n, Index = i })
                                        .OrderBy(x => x.N)
                                        .ToList();

            // 線形補間
            for (int i = 0; i < sortedIndices.Count - 1; i++)
            {
                double n1 = sortedIndices[i].N;
                double n2 = sortedIndices[i + 1].N;

                if (n1 <= targetN && targetN <= n2)
                {
                    double m1 = mOrQValues[sortedIndices[i].Index];
                    double m2 = mOrQValues[sortedIndices[i + 1].Index];

                    // 線形補間
                    double ratio = (n2 - n1) != 0 ? (targetN - n1) / (n2 - n1) : 0;
                    return m1 + ratio * (m2 - m1);
                }
            }

            return double.NaN;
        }

        /// <summary>
        /// 選択された限界状態に対応するNM曲線を取得
        /// </summary>
        /// <param name="level">描く荷重ケースの地震動レベル。損傷限界は検定・計算書と同じく、そのレベルの曲線を使う
        /// (以前は耐震グレードから決めており、グレード S でレベル1 のケースにレベル2 の曲線を描いていた)。</param>
        internal static (List<double> N, List<double> M) GetLimitStateNMCurve(PileSection pileSection, string limitState, int level)
        {
            // 選択肢の文字列 → 限界状態は LimitStateRule、曲線は PileSection.GetLimitNMCurve (検定と同じ選び方)。
            // 損傷限界はレベルで低減係数が変わる (レベル1 は β2 を乗じない)。
            // 以前はここに曲線の選び方を書き写していて、長期 (レベル0) のケースにレベル2 の損傷限界を描いていた
            // (検定の損傷限界の曲線はレベル1 と同じ)。
            if (!LimitStateRule.TryParseCurveOption(limitState, out bool factored, out var limit)) return (null, null);
            return pileSection.GetLimitNMCurve(factored, limit, LimitStateRule.DamageCurveLevel(level));
        }

        /// <summary>
        /// 選択された限界状態に対応するNQ曲線を取得
        /// </summary>
        internal static (List<double> N, List<double> Q) GetLimitStateNQCurve(PileSection pileSection, string limitState, int level, double monQd)
        {
            if (!LimitStateRule.TryParseCurveOption(limitState, out bool factored, out var limit)) return (null, null);
            return pileSection.GetLimitNQCurve(factored, limit, LimitStateRule.DamageCurveLevel(level), monQd);
        }

    }
}
