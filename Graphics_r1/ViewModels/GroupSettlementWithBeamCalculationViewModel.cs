using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PileDesign.Common;
using PileDesign.Models.InputData;
using PileDesign.Models.Results;
using PileDesign.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace PileDesign.ViewModels
{
    /// <summary>
    /// 個別矩形（基礎梁考慮）モード用 反復沈下解析ウィンドウの ViewModel。
    /// VerticalBeamCalculationViewModel と類似のレイアウト/フローで
    /// IterativeBeamSettlementService.Run を複数の荷重ケースに対し実行し結果を蓄積する。
    /// </summary>
    public partial class GroupSettlementWithBeamCalculationViewModel : ObservableObject, ICloseable
    {
        private readonly MainWindowViewModel _mainWindowViewModel;
        public InputModel InputModel => _mainWindowViewModel.CurrentInputModel;

        public event EventHandler RequestClose;
        public bool IsSaved { get; private set; }
        internal bool ReturnToInputsRequested { get; set; }

        public ICommand OkCommand { get; }
        public ICommand CancelCommand { get; }
        public IRelayCommand ExecuteAnalysisCommand { get; }
        public IRelayCommand CancelAnalysisCommand { get; }

        public GroupSettlementWithBeamCalculationViewModel(MainWindowViewModel mainWindowViewModel)
        {
            _mainWindowViewModel = mainWindowViewModel;
            // 保存できるのは解析を終えた (または前回の結果を読み込んだ) ときだけ。荷重がすべて 0 kN でも (=ケース自体が空でも) 保存できる。
            // 以前は保存ボタンを隠すだけで CanExecute が常に true だったので、Ctrl+Enter で解析中・取り消し・失敗のあとにも
            // 確定でき、途中までのケースだけを保存して前回の完全な結果を消していた
            OkCommand = new PileDesign.ViewModels.RelayCommand(_ => SaveAndClose(), _ => CanSave);
            CancelCommand = new PileDesign.ViewModels.RelayCommand(_ => DiscardAndClose());
            ExecuteAnalysisCommand = new CommunityToolkit.Mvvm.Input.AsyncRelayCommand(ExecuteAnalysisAsync);
            CancelAnalysisCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(CancelAnalysis);

            // 既に CaseRecords が存在する場合 (前回保存した結果あり) は読み込んで表示する
            LoadFromExistingCaseRecords();
        }

        /// <summary>
        /// InputModel.PileGroupSettlement.CaseRecords が既にある場合、それらを CaseResults / CalculationLog に読み込む。
        /// 解析を再実行せずに以前の結果を再表示できる。
        /// </summary>
        private void LoadFromExistingCaseRecords()
        {
            var pgs = InputModel?.PileGroupSettlement;
            if (pgs?.CaseRecords == null || pgs.CaseRecords.Count == 0) return;

            foreach (var rec in pgs.CaseRecords.Where(r => r.IsBeamAware))
            {
                // CaseRecord → GroupSettlementWithBeamCaseResult へ変換
                var caseResult = new GroupSettlementWithBeamCaseResult
                {
                    LoadCaseName = rec.LoadCaseName,
                    CaseKey = rec.CaseKey?.Clone(),
                    IsConverged = rec.IsConverged,
                    IterationCount = rec.IterationCount,
                    FinalResidual = rec.FinalResidual,
                    ConvergedRectLoads = [.. rec.RectLoads.Select(r => r.Clone())],
                    NodeResults = new ObservableCollection<FEM.VerticalBeamNodeResult>(rec.NodeResults ?? []),
                    BeamResults = new ObservableCollection<FEM.VerticalBeamBeamResult>(rec.BeamResults ?? []),
                    IterationLog = new List<string>(rec.IterationLog ?? []),
                };
                if (InputModel.PileLayoutItems != null)
                {
                    foreach (var pile in InputModel.PileLayoutItems)
                    {
                        rec.PileSettlements_mm.TryGetValue(pile.PileNo, out double s);
                        rec.PileReactions_kN.TryGetValue(pile.PileNo, out double pi);
                        rec.SpringStiffness.TryGetValue(pile.PileNo, out double k);
                        // 単杭沈下を含めて解いた記録は、群杭沈下と単杭沈下を別に持つ (杭頭の沈下はその和)。
                        // 旧方式の記録は杭頭の沈下だけを持つ (単杭沈下の欄は空)
                        var singles = rec.SinglePileSettlements_mm;
                        bool series = singles != null;
                        double ss = singles != null && singles.TryGetValue(pile.PileNo, out double v) ? v : double.NaN;
                        caseResult.PileResults.Add(new GroupSettlementWithBeamPileResult
                        {
                            PileNo = pile.PileNo,
                            X = pile.Point3D.X,
                            Y = pile.Point3D.Y,
                            Reaction_kN = pi,
                            Settlement_mm = series ? s + ss : s,
                            SteinbrennerSettlement_mm = series ? s : double.NaN,
                            SinglePileSettlement_mm = ss,
                            SpringStiffness_kN_per_m = k,
                        });
                    }
                }
                CaseResults.Add(caseResult);

                foreach (var line in rec.IterationLog ?? Enumerable.Empty<string>())
                    CalculationLog.Add(line);
                CalculationLog.Add("");
            }

            if (CaseResults.Count > 0)
            {
                IsAnalysisExecuted = true;
                int idx = pgs.ActiveCaseIndex;
                if (idx >= 0 && idx < CaseResults.Count) SelectedCaseResult = CaseResults[idx];
                else SelectedCaseResult = CaseResults[0];
            }
        }

        /// <summary>保存して閉じられるか (解析を終えていて、解析中でない)。</summary>
        internal bool CanSave => IsAnalysisExecuted && !IsAnalysisRunning;

        /// <summary>
        /// この画面で解析を実行し、終えた結果を持っているか。前回の結果を読み込んだだけなら false。
        /// </summary>
        internal bool HasFreshResults { get; private set; }

        /// <summary>直近に終えた解析の条件 (保存して閉じたときにメイン側が記録する)。終えていなければ null。</summary>
        internal Models.AnalysisRunMetadata? LastRunSettings { get; private set; }

        /// <summary>
        /// 反復の設定の写し (最大反復回数・収束許容誤差・ばねの下限と上限)。解析を始めるときに、入力の検査を通した直後に 1 回だけ取り、
        /// 全ケースにこれを渡す。記録する解析の条件 (<see cref="LastRunSettings"/>) も同じ写しから作る。
        /// </summary>
        /// <remarks>
        /// 2026-10-11 まで、ケースのループの中で画面のプロパティをケースごとに読み直していた。入力欄は実行中も触れ、
        /// 文字を打つたびに値が入るので、途中で変えると以降のケースだけ別の設定で解かれた。
        /// 入力の検査 (ValidateInput) を通したのは開始時の値なので、検査していない値 (0 や下限 &gt; 上限) で解くこともあり得た。
        /// </remarks>
        internal sealed record GroupBeamRunParameters(int MaxIterations, double ConvergenceTolerance, double KMin, double KMax);

        /// <summary>いまの画面の値から反復の設定の写しを取る。</summary>
        internal GroupBeamRunParameters CaptureRunParameters() => new(MaxIterations, ConvergenceTolerance, KMin, KMax);

        /// <summary>
        /// テスト用: 1 ケース分の反復解析の代わりに呼ぶ (ケース名・荷重・反復の設定を受け取る)。画面からは設定しない。
        /// </summary>
        internal Func<string, Dictionary<int, double>, GroupBeamRunParameters, IterativeBeamSettlementResult>? CaseRunnerForTesting { get; set; }

        /// <summary>解析の条件 (結果と一緒に保存し、計算書の「解析の実行条件」に書く)。</summary>
        internal Models.AnalysisRunMetadata CaptureRunSettings() => CaptureRunSettings(CaptureRunParameters());

        /// <summary>反復の設定の写し <paramref name="p"/> を使って、記録する解析の条件を作る。</summary>
        internal Models.AnalysisRunMetadata CaptureRunSettings(GroupBeamRunParameters p)
        {
            var cases = new List<string>();
            if (LoadSource == SourceRectLoads) cases.Add("VL");
            else
            {
                if (AnalyzeVL) cases.Add("VL");
                if (AnalyzeLevel1) cases.Add("L1");
                if (AnalyzeLevel2) cases.Add("L2");
            }
            var pgs = InputModel?.PileGroupSettlement;
            var m = _mainWindowViewModel;
            return new Models.AnalysisRunMetadata
            {
                Kind = Models.AnalysisKind.GroupSettlement,
                Variant = Models.AnalysisRunMetadata.GroupWithBeamVariant,
                ExecutedAt = DateTime.Now,
                ApplicationVersion = MainWindowViewModel.AppVersion,
                MaximumIterations = p.MaxIterations,
                BaseResidualTolerance = p.ConvergenceTolerance,
                Conditions =
                [
                    new("荷重の出所", LoadSource),
                    new("荷重", cases.Count > 0 ? string.Join("・", cases) : "なし"),
                    new("ばねの範囲", $"{p.KMin:G} 〜 {p.KMax:G} kN/m"),
                    new("荷重面の標高", $"{pgs?.LoadingPlaneAltitude:0.###} m"),
                    new("土層", $"{pgs?.SettlementSoilLayers?.Count ?? 0} 層"),
                    new("格子の間隔", $"X {m.GroupPileSettlementXSpacing:0.###} m・Y {m.GroupPileSettlementYSpacing:0.###} m"),
                ],
            };
        }

        private void SaveAndClose()
        {
            if (!CanSave) return;

            // 前回の結果を読み込んで見ただけ (この画面で解析していない) なら、記録には触らずに閉じる。
            // 以前はここで記録を作り直し、コンタ図を<b>今の</b>沈下用土層・格子で計算し直していた。杭の沈下・反力は
            // 前回の解析のまま、コンタだけが今の入力という混ざった結果を「保存」していた。入力が変わっていれば、
            // 結果は群杭沈下解析（基礎梁あり）の「再実行が必要」として表示される (解析し直せば最新になる)
            if (!HasFreshResults)
            {
                IsSaved = false;
                RequestClose?.Invoke(this, EventArgs.Empty);
                return;
            }

            // 解析に失敗したケース (入力が足りず組めない・沈下が数値にならない・釣合いが取れない) は確定しない。
            // 未収束とは違い、値そのものを設計値として扱えない。以前は未収束と同じ扱いで、確認すれば確定できた
            var failed = CaseResults.Where(c => c.Failure != null).ToList();
            if (failed.Count > 0)
            {
                Services.MessageService.Show(
                    "次のケースは解析に失敗したため、確定できません。\n\n"
                    + string.Join("\n", failed.Select(c => $"・{c.LoadCaseName}: {c.Failure}"))
                    + "\n\n計算ログと入力条件を確認して、再計算してください。",
                    "解析に失敗したケースがあります", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            // 杭の結果が欠けたケースは確定しない。欠けた値を 0 kN・0 mm として保存すると、本当に 0 の結果と区別できない
            var incomplete = CaseResults.Where(c => c.MissingPileNos.Count > 0).ToList();
            if (incomplete.Count > 0)
            {
                Services.MessageService.Show(
                    "次のケースは一部の杭の結果が得られていないため、確定できません。\n\n"
                    + string.Join("\n", incomplete.Select(c => $"・{c.LoadCaseName}: 杭No.{string.Join(", ", c.MissingPileNos)}"))
                    + "\n\n杭の土層-杭セット・単杭沈下の結果・基礎梁との接続を確認して、再計算してください。",
                    "結果が欠けているケースがあります", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            // 反復が収束しなかったケースは、沈下・コンタを設計値として使えない。確定する前に知らせて選んでもらう
            // (以前は収束状態を記録するだけで、確定した結果として黙って保存していた)
            var unconverged = CaseResults.Where(c => !c.IsConverged).Select(c => c.LoadCaseName).ToList();
            if (unconverged.Count > 0)
            {
                var answer = Services.MessageService.Show(
                    "次のケースは反復が収束していません。\n\n" + string.Join("\n", unconverged.Select(n => "・" + n))
                    + "\n\nこのケースの沈下量・コンタ図・検定は設計値として使えません (検定は「未収束」として判定しません)。"
                    + "最大反復回数・収束許容誤差を見直して再計算することを勧めます。\n\nこのまま確定しますか？",
                    "未収束のケースがあります", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning);
                if (answer != System.Windows.MessageBoxResult.Yes) return;
            }

            if (InputModel?.PileGroupSettlement != null && CaseResults.Count > 0)
            {
                const string thisLoadingType = "個別矩形（基礎梁考慮）";
                var pgs = InputModel.PileGroupSettlement;

                // 同じ LoadingType の既存レコードのみ除く (他タイプの結果は保持)。
                // 結果は今回の実行の<b>新しい実体</b>にする (前の結果を持っている側を書き換えない)
                var records = (pgs.CaseRecords ?? [])
                    .Where(r => !(r.LoadingType == thisLoadingType
                                  || (string.IsNullOrEmpty(r.LoadingType) && r.IsBeamAware)))
                    .ToList();

                // 新規レコードを追加 (各ケースのグリッドコンタも事前計算)
                var addedRecords = new List<GroupSettlementCaseRecord>();
                foreach (var cr in CaseResults)
                {
                    var record = new GroupSettlementCaseRecord
                    {
                        LoadCaseName = cr.LoadCaseName,
                        CaseKey = cr.CaseKey?.Clone(),
                        LoadingType = thisLoadingType,
                        IsBeamAware = true,
                        IsConverged = cr.IsConverged,
                        IterationCount = cr.IterationCount,
                        FinalResidual = cr.FinalResidual,
                        RectLoads = [.. cr.ConvergedRectLoads.Select(r => r.Clone())],
                        NodeResults = new List<FEM.VerticalBeamNodeResult>(cr.NodeResults),
                        BeamResults = new List<FEM.VerticalBeamBeamResult>(cr.BeamResults),
                        IterationLog = new List<string>(cr.IterationLog ?? []),
                        // 群杭沈下の欄は基礎梁なしの記録と同じく群杭沈下の分 (再配分後の荷重で)。単杭沈下は別に持ち、
                        // 合計は 2 つの和 (収束していれば基礎梁モデルの杭頭の沈下と許容誤差の内で一致)。
                        // 以前は杭頭の沈下 (群杭沈下だけのばねで解いた値) をここに入れ、検定が柱軸力での単杭沈下を足していた
                        PileSettlements_mm = cr.PileResults.ToDictionary(p => p.PileNo, p => p.SteinbrennerSettlement_mm),
                        SinglePileSettlements_mm = cr.PileResults.ToDictionary(p => p.PileNo, p => p.SinglePileSettlement_mm),
                        PileReactions_kN = cr.PileResults.ToDictionary(p => p.PileNo, p => p.Reaction_kN),
                        SpringStiffness = cr.PileResults.ToDictionary(p => p.PileNo, p => p.SpringStiffness_kN_per_m),
                    };

                    // ケース別のグリッドコンタを Steinbrenner で計算 (収束した矩形荷重を入力)。
                    // 反復計算は各杭頭でのみ収束判定するため、収束時点では土層グリッドの沈下値が
                    // 計算されていない。ここで最終段階の矩形荷重を使って改めてグリッド全体の
                    // Steinbrenner を回しコンタ図を得る。
                    record.SettlementGridData = ComputeGridData(cr.ConvergedRectLoads, pgs);
                    records.Add(record);
                    addedRecords.Add(record);
                }

                // 表示中の (SelectedCaseResult) ケースをアクティブにして既存表示と互換維持
                int activeLocal = SelectedCaseResult != null
                    ? CaseResults.IndexOf(SelectedCaseResult) : 0;
                if (activeLocal < 0 || activeLocal >= addedRecords.Count) activeLocal = 0;
                var activeRec = addedRecords[activeLocal];
                pgs.Result = pgs.Result.With(records, records.IndexOf(activeRec), thisLoadingType);
                _mainWindowViewModel.EnsureSettlementResultSharedWithSnapshot();

                // 主画面 Canvas のコンタ描画用: SettlementGridX/Y を再計算
                // (反復解析を直接実行した場合 PerformSettlementAnalysis を経由しないため、
                //  pgs.SettlementGridX/Y が空のままになり Canvas の早期リターンでコンタが描けない)
                pgs.SetGridX(_mainWindowViewModel.GroupPileSettlementXMin,
                             _mainWindowViewModel.GroupPileSettlementXMax,
                             _mainWindowViewModel.GroupPileSettlementXOffset,
                             _mainWindowViewModel.GroupPileSettlementXSpacing,
                             InputModel.GridXItems);
                pgs.SetGridY(_mainWindowViewModel.GroupPileSettlementYMin,
                             _mainWindowViewModel.GroupPileSettlementYMax,
                             _mainWindowViewModel.GroupPileSettlementYOffset,
                             _mainWindowViewModel.GroupPileSettlementYSpacing,
                             InputModel.GridYItems);

                // ActiveCase の RectLoads / SettlementGridData / 各杭沈下を legacy フィールドへ反映
                ApplyActiveCaseToLegacyFields(pgs, activeRec, InputModel?.PileLayoutItems);
            }
            IsSaved = true;
            RequestClose?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// 指定ケースの沈下量を pgs.SettlementGridData / pile.GroupPileSettlement へコピーする。
        ///
        /// 杭は引数で受け取る。以前は <c>Application.Current.MainWindow.DataContext</c> から
        /// ViewModel を辿っていたが、モデルを同期するだけの処理が実行中のウィンドウに依存するうえ、
        /// <c>MainWindow</c> は UI スレッドの持ち物なので<b>別スレッドから呼ぶと例外になる</b>
        /// (テストからも呼べない)。呼び出し側はいずれも入力モデルを持っている。
        /// </summary>
        public static void ApplyActiveCaseToLegacyFields(
            PileGroupSettlement pgs,
            GroupSettlementCaseRecord record,
            IEnumerable<PileLayoutDataItem>? piles = null)
        {
            if (pgs == null || record == null) return;
            // pgs.RectLoads は利用者の入力なので上書きしない。
            // 収束後の荷重を見せたい場面は pgs.ActiveRectLoads (= このケースの荷重) を読む。
            //
            // コンタの複製 (pgs.SettlementGridData) には書かない。読み手はもう居らず、
            // 書くと保存ファイルに複製が復活してケース側の要素が $ref になる。
            // 空のまま残すことで、新しく保存するファイルからは中身が消える。

            // 杭ごとの沈下量も書かない。表示は結果 (記録) から引くので、
            // 表示中のケースが変わったことだけ知らせる。
            if (piles == null) return;
            foreach (var pile in piles) pile.NotifyGroupPileSettlementChanged();
        }

        private ObservableCollection<SettlementGridDataItem> ComputeGridData(
            ObservableCollection<RectLoad> rects, PileGroupSettlement pgs)
        {
            if (pgs?.SettlementSoilLayers == null) return [];
            // メイン VM のグリッド座標を取得して Steinbrenner で各点の沈下を計算
            var xs = PileGroupSettlement.GetCoord(
                _mainWindowViewModel.GroupPileSettlementXMin,
                _mainWindowViewModel.GroupPileSettlementXMax,
                _mainWindowViewModel.GroupPileSettlementXOffset,
                _mainWindowViewModel.GroupPileSettlementXSpacing,
                InputModel.GridXItems);
            var ys = PileGroupSettlement.GetCoord(
                _mainWindowViewModel.GroupPileSettlementYMin,
                _mainWindowViewModel.GroupPileSettlementYMax,
                _mainWindowViewModel.GroupPileSettlementYOffset,
                _mainWindowViewModel.GroupPileSettlementYSpacing,
                InputModel.GridYItems);
            // コンタも各杭の沈下と同じく、荷重面より上の土層を除いて計算する
            var effectiveLayers = PileGroupSettlement.GetEffectiveLayersForAnalysis(
                pgs.SoilLayersTopAltitude, pgs.LoadingPlaneAltitude, pgs.SettlementSoilLayers);
            return SettlementAnalysisService.CalculateGridSettlementsPublic(xs, ys, rects, effectiveLayers);
        }


        private void DiscardAndClose()
        {
            CancelRunningAnalysis();
            IsSaved = false;
            RequestClose?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// 閉じる (保存しない・× ボタン) ときに、走っている解析を止める。以前は止めておらず、閉じたあとも計算が回り続けて
        /// 編集中の入力を読み、失敗すると閉じた画面のエラーが出た。
        /// </summary>
        internal void CancelRunningAnalysis()
        {
            IsClosed = true;
            _cancellationTokenSource?.Cancel();
        }

        /// <summary>画面を閉じたか。閉じたあとの解析の失敗は知らせない (ログにだけ残す)。</summary>
        internal bool IsClosed { get; private set; }

        // ── 解析パラメータ ──

        /// <summary>荷重の出所: 群杭沈下ウィンドウの「荷重条件」タブの矩形荷重 (杭ごと)。VL 1 ケースだけ。</summary>
        public const string SourceRectLoads = "荷重条件の矩形荷重（VL）";
        /// <summary>荷重の出所: 杭配置の軸力。荷重条件の矩形荷重は使わない。</summary>
        public const string SourceAxialForce = "杭の軸力（VL・L1・L2）";

        // 以前の呼び名は「矩形荷重 / 杭軸力」。「杭軸力」を選ぶと荷重条件タブの荷重を使わないことが名前から読めず、
        // 荷重条件で入れた荷重が効いていると思い込めた。どこの荷重を使うかを名前に入れる
        [ObservableProperty]
        private string _loadSource = SourceRectLoads;

        public string[] LoadSourceOptions { get; } = [SourceRectLoads, SourceAxialForce];

        partial void OnLoadSourceChanged(string value)
        {
            // 矩形荷重は VL 1 ケースのみ対応 (RectLoad は荷重ケース別に持たない)
            if (value == SourceRectLoads)
            {
                AnalyzeLevel1 = false;
                AnalyzeLevel2 = false;
            }
            OnPropertyChanged(nameof(IsAxialSource));
            OnPropertyChanged(nameof(PlannedCasesText));
            OnPropertyChanged(nameof(RunSummaryText));
        }

        public bool IsAxialSource => LoadSource == SourceAxialForce;

        [ObservableProperty]
        private bool _analyzeVL = true;

        [ObservableProperty]
        private bool _analyzeLevel1;

        [ObservableProperty]
        private bool _analyzeLevel2;

        [ObservableProperty]
        private int _maxIterations = 100;

        [ObservableProperty]
        private double _convergenceTolerance = 1e-6;

        [ObservableProperty]
        private double _kMin = 1e3;

        [ObservableProperty]
        private double _kMax = 1e10;

        // ── ライブステータス ──

        [ObservableProperty]
        private bool _isAnalysisRunning;

        [ObservableProperty]
        private bool _isAnalysisExecuted;

        // 保存ボタンの有効・無効は CanSave の材料 (解析を終えたか・解析中か) が変わったときに知らせて更新する。
        // 自前の RelayCommand は WPF の再評価 (CommandManager.RequerySuggested) につながっておらず、知らせないと
        // ボタンは束縛した時点 (画面を開いた時点) の可否のまま動かない。2026-10-11 に CanSave を足したとき知らせておらず、
        // 前回の結果がないまま開いて解析すると、保存ボタンが現れても押せなかった (Ctrl+Enter だけは確定できた)
        partial void OnIsAnalysisExecutedChanged(bool value) => NotifyCanSaveChanged();
        partial void OnIsAnalysisRunningChanged(bool value) => NotifyCanSaveChanged();

        private void NotifyCanSaveChanged()
        {
            if (OkCommand is not PileDesign.ViewModels.RelayCommand ok) return;
            // ボタンは UI スレッドの持ち物。解析の続き (await のあと) は通常 UI スレッドで走るが、そうでないときは UI スレッドへ回す
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) ok.RaiseCanExecuteChanged();
            else dispatcher.BeginInvoke(new Action(ok.RaiseCanExecuteChanged));
        }

        [ObservableProperty]
        private double _currentProgress;

        [ObservableProperty]
        private string _statusText = "";

        // ── 結果格納 ──

        public ObservableCollection<string> CalculationLog { get; } = [];

        public ObservableCollection<GroupSettlementWithBeamCaseResult> CaseResults { get; } = [];

        [ObservableProperty]
        private GroupSettlementWithBeamCaseResult _selectedCaseResult;

        private CancellationTokenSource _cancellationTokenSource;

        // ── 解析実行 ──

        private async Task ExecuteAnalysisAsync()
        {
            // 入力データの整合性ゲート (杭体・地盤・寸法・配筋など)
            // この解析 (群杭沈下・基礎梁あり) は、杭頭ばねに単杭沈下の荷重-沈下曲線を群杭沈下と直列に使う (2026-12-06 から)。
            // 曲線が無い・入力の変更前のものなら、確認ではなく止める (ValidateInput。利用者の判断)

            if (!PileDesign.Services.CheckInputData.ValidateForAnalysis(InputModel, "群杭沈下解析"))
                return;

            string error = ValidateInput();
            if (error != null)
            {
                MessageService.Show(error, "入力エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            IsAnalysisRunning = true;
            IsAnalysisExecuted = false;
            HasFreshResults = false;
            LastRunSettings = null;
            // 反復の設定は、検査を通した値を解析を始めるときに 1 回だけ取り、全ケースにこれを渡す。
            // 記録する条件も同じ写しから作る (記録するのは解析に使った値)
            var runParameters = CaptureRunParameters();
            var runSettings = CaptureRunSettings(runParameters);
            CurrentProgress = 0;
            CaseResults.Clear();
            CalculationLog.Clear();
            _cancellationTokenSource = new CancellationTokenSource();
            var token = _cancellationTokenSource.Token;

            try
            {
                // 解析対象ケースを構築
                var cases = BuildCaseList();
                int total = cases.Count;
                if (total == 0)
                {
                    AddLog("[WARN] 解析対象ケースが 1 つもありません。");
                    return;
                }

                for (int i = 0; i < total; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var (label, caseKey, ppi) = cases[i];
                    StatusText = $"反復解析: {label} ({i + 1}/{total})";

                    // 取り消しは計算の中 (反復ごと) まで渡す。取り消されたあとに終わった計算の結果は載せない
                    // (以前は渡しておらず、最後のケースの計算中に取り消すと、その結果を載せて「解析完了」にしていた)
                    var serviceResult = await Task.Run(() =>
                        CaseRunnerForTesting?.Invoke(label, ppi, runParameters)
                        ?? IterativeBeamSettlementService.Run(
                            InputModel, ppi, label,
                            runParameters.MaxIterations, runParameters.ConvergenceTolerance,
                            runParameters.KMin, runParameters.KMax, token),
                        token);
                    token.ThrowIfCancellationRequested();

                    foreach (var line in serviceResult.Log)
                        AddLog(line);
                    AddLog("");

                    var caseResult = ToCaseResult(label, caseKey, ppi, serviceResult);
                    Application.Current?.Dispatcher.Invoke(() => CaseResults.Add(caseResult));

                    CurrentProgress = (i + 1.0) / total * 100;
                }

                token.ThrowIfCancellationRequested();
                IsAnalysisExecuted = true;
                HasFreshResults = true;
                // メイン側の「沈下結果は最新」の印と実行条件の記録は、保存して閉じたときにメイン側が付ける
                LastRunSettings = runSettings;
                // 失敗したケース・結果が欠けたケースがあっても、残りのケースは解いて全体を見せる (どのケースが駄目かが一度に分かる)。
                // 確定は SaveAndClose で止める。以前はこの区別をせず「解析完了」とだけ出していた
                var notConfirmable = CaseResults.Where(c => !c.IsConfirmable).ToList();
                StatusText = notConfirmable.Count == 0 ? "解析完了"
                    : $"解析終了：確定できないケースが {notConfirmable.Count} 件あります。ケースの注意と計算ログを確認してください";
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    // 初めに見せるケース: 確定できないケースがあればその先頭 (どこが駄目かを先に見せる)
                    if (CaseResults.Count > 0) SelectedCaseResult = CaseResults[0];
                    if (notConfirmable.Count > 0) SelectedCaseResult = notConfirmable[0];
                });
            }
            catch (OperationCanceledException)
            {
                AddLog("解析がキャンセルされました。");
                StatusText = "キャンセル";
            }
            catch (Exception ex)
            {
                AddLog($"[ERROR] 解析中に例外: {ex.Message}");
                if (IsClosed) Serilog.Log.Error(ex, "群杭沈下解析（基礎梁あり）に失敗しました (画面を閉じたあと)");
                else MessageService.ShowError($"解析エラー", ex, "エラー");
                StatusText = "エラー";
            }
            finally
            {
                IsAnalysisRunning = false;
                _cancellationTokenSource?.Dispose();
                _cancellationTokenSource = null;
            }
        }

        private void CancelAnalysis() => _cancellationTokenSource?.Cancel();

        private void AddLog(string line)
            => Application.Current?.Dispatcher.Invoke(() => CalculationLog.Add(line));

        // ── 入力検証 ──

        internal string ValidateInput()
        {
            if (InputModel?.PileLayoutItems == null || InputModel.PileLayoutItems.Count == 0)
                return "杭配置データが定義されていません。";
            if (InputModel.FoundationBeamInput?.Beams == null || InputModel.FoundationBeamInput.Beams.Count == 0)
                return "基礎梁が定義されていません。";
            if (InputModel.PileGroupSettlement?.SettlementSoilLayers == null
                || InputModel.PileGroupSettlement.SettlementSoilLayers.Count == 0)
                return "群杭沈下用土層が 1 層以上必要です。";
            // 杭頭ばねに単杭沈下を群杭沈下と直列に含める。単杭沈下の結果が無い・入力の変更前のものなら解かない
            // (群杭沈下だけで代わりに解くことはしない。利用者の判断 2026-12-06)
            if (IterativeBeamSettlementService.DescribeMissingSinglePileCurves(InputModel, InputModel.PileLayoutItems) is { } noSingle)
                return noSingle;
            if (_mainWindowViewModel.IsSettlementResultStale(SettlementAnalyses.SinglePile))
                return "単杭沈下解析の結果が入力の変更前のものです。群杭沈下解析（基礎梁あり）は単杭沈下を杭頭ばねに含めるので、"
                    + "単杭沈下解析をやり直してから解析してください。";
            // 確定するときにコンタ図の格子を作るので、格子の入力も解く前に確かめる
            var m = _mainWindowViewModel;
            string? gridProblem = SettlementAnalysisService.DescribeGridProblem(
                m.GroupPileSettlementXMin, m.GroupPileSettlementXMax, m.GroupPileSettlementYMin, m.GroupPileSettlementYMax,
                m.GroupPileSettlementXOffset, m.GroupPileSettlementYOffset, m.GroupPileSettlementXSpacing, m.GroupPileSettlementYSpacing,
                InputModel.GridXItems, InputModel.GridYItems);
            if (gridProblem != null) return gridProblem;
            // 土層の値・荷重面の範囲・矩形の形・反復の設定は、基礎梁なしの解析と同じ検査を通す。
            // 以前は土層の誤りが計算ログにしか出ず、全杭の結果が欠けてから見当違いの理由で止まり、
            // 荷重面が土層の範囲外でも全層を荷重面より下とみなして解いていた
            var pgs = InputModel.PileGroupSettlement;
            var layerProblems = Steinnbrener.DescribeLayerProblems(pgs.SettlementSoilLayers);
            layerProblems.AddRange(pgs.DescribeLayerThicknessMismatch());
            if (layerProblems.Count > 0)
                return string.Join("\n", layerProblems) + "\n群杭沈下ウィンドウの「土層」タブで直してください。";
            if (pgs.DescribeLoadingPlaneProblem() is { } planeProblem)
                return planeProblem;
            var shapeProblems = PileGroupSettlement.DescribeRectLoadShapeProblems(pgs.RectLoads);
            if (shapeProblems.Count > 0)
                return string.Join("\n", shapeProblems.Take(10)) + "\n群杭沈下ウィンドウの「荷重条件」タブで直してください。";
            if (MaxIterations < 1)
                return "最大反復回数は 1 以上にしてください。";
            if (!(double.IsFinite(ConvergenceTolerance) && ConvergenceTolerance > 0 && ConvergenceTolerance < 0.1))
                return "収束許容誤差は 0 より大きく 0.1 より小さい値にしてください (大きいと 1 回目で「収束」になります)。";
            if (!(double.IsFinite(KMin) && double.IsFinite(KMax) && KMin > 0 && KMin <= KMax))
                return "ばねの下限・上限は 0 < 下限 ≤ 上限 にしてください。";

            // 荷重の出所に関わらず見る (杭の軸力でも、矩形の寸法は荷重条件の矩形から読む)
            if (IterativeBeamSettlementService.DescribeDuplicatePileRects(InputModel.PileGroupSettlement.RectLoads) is { } duplicate)
                return duplicate;

            if (LoadSource == SourceRectLoads)
            {
                var rects = InputModel.PileGroupSettlement.RectLoads;
                if (rects == null || rects.Count == 0 || rects.All(r => r.QA == 0))
                    return "荷重条件の矩形荷重が定義されていません (または全て 0)。\n群杭沈下ウィンドウの「荷重条件」タブで「杭ごとの矩形を作り直す」を押すか、荷重を入力してください。";
                if (DescribeRectLoadLinkProblem() is { } linkProblem) return linkProblem;
                if (!AnalyzeVL)
                    return "荷重条件の矩形荷重を使うときは VL のケースだけを解きます。VL を ON にしてください。";
            }
            else // 杭の軸力
            {
                if (!AnalyzeVL && !AnalyzeLevel1 && !AnalyzeLevel2)
                    return "少なくとも 1 つの荷重ケースを選択してください。";
                if (AnalyzeLevel1 && (InputModel.LoadCasesInput?.LoadCasesLevel1?.Count ?? 0) == 0)
                    return "レベル 1 の荷重ケースがありません。リボンの「荷重」で追加するか、レベル 1 のチェックを外してください。";
                if (AnalyzeLevel2 && (InputModel.LoadCasesInput?.LoadCasesLevel2?.Count ?? 0) == 0)
                    return "レベル 2 の荷重ケースがありません。リボンの「荷重」で追加するか、レベル 2 のチェックを外してください。";
                var planned = PlannedSeismicCases();
                if (AnalyzeLevel1 && !planned.Any(c => c.Level == 1))
                    return "レベル 1 に解析対象の荷重ケースがありません (荷重ケースの「解析対象」「適用」を確認してください)。";
                if (AnalyzeLevel2 && !planned.Any(c => c.Level == 2))
                    return "レベル 2 に解析対象の荷重ケースがありません (荷重ケースの「解析対象」「適用」を確認してください)。";
                // 分離入力で適用する組合せが無いと、地震時の軸力を決められない (以前は分けない入力の古い値で解いた)
                if ((AnalyzeLevel1 || AnalyzeLevel2) && SeismicAxialForces.NoApplicableCombinationMessage(InputModel) is { } noCombination)
                    return noCombination;
                if (DescribeZeroAxialCases() is { } zero) return zero;
            }
            return null;
        }

        /// <summary>
        /// 荷重条件の矩形荷重が杭と 1 対 1 に対応していなければ、その理由。対応していれば null。
        ///
        /// <para>基礎梁ありの解析は荷重を杭ごとに与える (杭に紐付いた矩形の QA をその杭の荷重にする)。
        /// 以前は紐付かない矩形 (任意矩形・建物全体の矩形など) を黙って捨て、紐付く矩形が 1 つもなければ
        /// 荷重 0 のまま解いていた。一部だけを使うと荷重の合計が入力と食い違うので、まとめて止める。</para>
        /// </summary>
        internal string? DescribeRectLoadLinkProblem()
        {
            var rects = InputModel?.PileGroupSettlement?.RectLoads;
            var piles = InputModel?.PileLayoutItems;
            if (rects == null || piles == null) return null;
            var pileNos = piles.Select(p => p.PileNo).ToHashSet();
            var unlinked = rects.Where(r => !pileNos.Contains(r.LinkedPileNo)).ToList();
            var linkedNos = rects.Where(r => pileNos.Contains(r.LinkedPileNo)).Select(r => r.LinkedPileNo).ToHashSet();
            var withoutRect = piles.Where(p => !linkedNos.Contains(p.PileNo)).Select(p => p.PileNo).ToList();
            if (unlinked.Count == 0 && withoutRect.Count == 0) return null;

            var lines = new List<string> { "基礎梁ありの解析は、荷重を杭ごとの矩形で与えます。荷重条件の矩形荷重が杭と対応していないので、解析できません。" };
            if (unlinked.Count > 0)
                lines.Add($"・杭に対応しない矩形が {unlinked.Count} 件あります (荷重の合計 {unlinked.Sum(r => r.QA):F1} kN)。この荷重は解析に入りません。");
            if (withoutRect.Count > 0)
                lines.Add($"・矩形のない杭が {withoutRect.Count} 本あります (杭No. {string.Join(", ", withoutRect.Take(10))}{(withoutRect.Count > 10 ? " ほか" : "")})。この杭には荷重がかかりません。");
            lines.Add("");
            // 杭の軸力が入っていないモデルで軸力へ切り替えさせると、荷重 0 の解析へ案内することになる
            bool hasAxial = piles.Any(p => Math.Abs(p.AxialForceVL) > 1e-9);
            lines.Add("群杭沈下ウィンドウの「荷重条件」タブで「杭ごとの矩形を作り直す」を押すと、杭ごとの矩形 (荷重は軸力から) に置き換わります。"
                + (hasAxial ? "または、荷重の出所を「" + SourceAxialForce + "」にしてください。"
                            : "ただし杭の軸力が入っていないので、作り直す前にメイン画面の「杭」→「軸力」タブで軸力を入れてください。"));
            return string.Join("\n", lines);
        }

        /// <summary>
        /// 杭の軸力を荷重にするとき、杭の軸力の合計が 0 のケースがあればその理由。なければ null。
        ///
        /// <para>以前は軸力を入れていないモデル (群杭沈下の例題など) でも解き、荷重 0 のまま 1 回で「収束」して
        /// 全杭 0 の結果を保存できた。0 であることは計算ログの [WARN] 1 行でしか分からなかった
        /// (荷重条件の矩形荷重のほうは、すべて 0 なら実行前に止めている)。</para>
        /// </summary>
        internal string? DescribeZeroAxialCases()
        {
            var zero = BuildCaseList().Where(c => c.Ppi.Values.All(v => Math.Abs(v) < 1e-9)).Select(c => c.Label).ToList();
            if (zero.Count == 0) return null;
            return $"杭の軸力の合計が 0 のケースがあります ({string.Join(" / ", zero.Take(5))}{(zero.Count > 5 ? " ほか" : "")})。荷重 0 では沈下を求められないので、解析できません。\n\n"
                + "メイン画面の「杭」→「軸力」タブで杭の軸力を入れるか、荷重の出所を「" + SourceRectLoads + "」にしてください。";
        }

        /// <summary>実行ボタンの上に出す、これから解く内容のまとめ (解析方法・荷重の出所・対象ケース・荷重合計)。</summary>
        public string RunSummaryText
        {
            get
            {
                var lines = new List<string> { "解析方法: 基礎梁あり (基礎梁と杭頭ばねの釣り合いを反復)" };
                lines.Add("荷重の出所: " + LoadSource);
                if (IsAxialSource) lines.Add("　※ 荷重条件タブの矩形荷重 (手入力の荷重を含む) は使いません");
                lines.Add(PlannedCasesText);
                var piles = InputModel?.PileLayoutItems;
                if (piles != null)
                {
                    if (!IsAxialSource)
                    {
                        var pileNos = piles.Select(p => p.PileNo).ToHashSet();
                        var rects = InputModel!.PileGroupSettlement?.RectLoads;
                        double used = rects?.Where(r => pileNos.Contains(r.LinkedPileNo)).Sum(r => r.QA) ?? 0;
                        lines.Add($"荷重合計 (VL): {used:F1} kN");
                    }
                    else if (AnalyzeVL)
                        lines.Add($"荷重合計 (VL): {piles.Sum(p => p.AxialForceVL):F1} kN");
                }
                return string.Join("\n", lines);
            }
        }

        // ── 荷重ケース構築 ──

        private List<(string Label, ResultCaseIdentity Key, Dictionary<int, double> Ppi)> BuildCaseList()
        {
            var list = new List<(string, ResultCaseIdentity, Dictionary<int, double>)>();
            var piles = InputModel.PileLayoutItems;

            if (LoadSource == SourceRectLoads)
            {
                // 各 RectLoad の LinkedPileNo (= pile.PileNo) → QA を集約
                var ppi = piles.ToDictionary(p => p.PileNo, p => 0.0);
                foreach (var r in InputModel.PileGroupSettlement.RectLoads)
                {
                    if (r.LinkedPileNo > 0 && ppi.ContainsKey(r.LinkedPileNo))
                        ppi[r.LinkedPileNo] += r.QA;
                }
                list.Add(("矩形荷重 (VL)", ResultCaseIdentity.LongTerm(), ppi));
                return list;
            }

            // 杭軸力ソース
            if (AnalyzeVL)
            {
                var ppi = piles.ToDictionary(p => p.PileNo, p => p.AxialForceVL);
                list.Add(("杭軸力 VL", ResultCaseIdentity.LongTerm(), ppi));
            }
            // 地震時は、水平解析と同じく「解析対象」の荷重ケースだけ (適用しないケースも除く)。
            // 以前はレベルの荷重ケースをすべて並べ、解析対象・適用を外したケースまで解いていた
            // 地震時軸力の分離入力では組合せごとに解く (全杭の軸力を 1 つの荷重状態として解くため)。
            // 分離入力でなければ組合せは null の 1 件で、従来どおり。
            var combinations = SeismicAxialForces.CombinationsForVerticalAnalysis(InputModel);
            foreach (var lc in PlannedSeismicCases())
            {
                foreach (var combination in combinations)
                {
                    int idx = lc.No - 1;   // 杭の地震時軸力は荷重ケースの並び (= 番号 - 1) に対応する
                    var ppi = piles.ToDictionary(p => p.PileNo, p =>
                    {
                        if (combination != null)
                            return SeismicAxialForces.ForVerticalAnalysis(InputModel, p, lc.No, lc.Level, combination);
                        var forces = lc.Level == 1 ? p.AxialForceLevel1s : p.AxialForceLevel2s;
                        return idx >= 0 && idx < (forces?.Count ?? 0) ? forces![idx] : 0.0;
                    });
                    list.Add((CaseLabel(lc) + SeismicAxialForces.CombinationSuffix(combination),
                        ResultCaseIdentity.Seismic(lc.Level, lc.No, lc.LoadName, combination), ppi));
                }
            }
            return list;
        }

        private static string CaseLabel(LoadCase lc) => $"L{lc.Level}-{lc.No}: {lc.LoadName}";

        /// <summary>
        /// 解く地震時の荷重ケース。選んだレベルのうち、解析対象 (IsAnalysisTarget) で適用する (IsApplicable) もの。
        /// 杭軸力を荷重にするときだけ (矩形荷重は VL 1 ケース)。
        /// </summary>
        internal List<LoadCase> PlannedSeismicCases()
        {
            var cases = new List<LoadCase>();
            if (LoadSource != SourceAxialForce || InputModel?.LoadCasesInput == null) return cases;
            foreach (var lc in InputModel.LoadCasesInput.AnalysisTargetSeismicLoadCases)
            {
                if (lc == null || !lc.IsApplicable) continue;
                if ((lc.Level == 1 && AnalyzeLevel1) || (lc.Level == 2 && AnalyzeLevel2)) cases.Add(lc);
            }
            return cases;
        }

        /// <summary>実行前に出す、これから解くケースの件数と名前。</summary>
        public string PlannedCasesText
        {
            get
            {
                var names = new List<string>();
                if (LoadSource == SourceRectLoads) names.Add("矩形荷重 (VL)");
                else if (AnalyzeVL) names.Add("杭軸力 VL");
                var combinations = SeismicAxialForces.CombinationsForVerticalAnalysis(InputModel);
                names.AddRange(PlannedSeismicCases().SelectMany(lc => combinations.Select(c => CaseLabel(lc) + SeismicAxialForces.CombinationSuffix(c))));
                return names.Count == 0 ? "解くケースがありません"
                    : $"解くケース {names.Count} 件: " + string.Join(" / ", names);
            }
        }

        partial void OnAnalyzeVLChanged(bool value) { OnPropertyChanged(nameof(PlannedCasesText)); OnPropertyChanged(nameof(RunSummaryText)); }
        partial void OnAnalyzeLevel1Changed(bool value) { OnPropertyChanged(nameof(PlannedCasesText)); OnPropertyChanged(nameof(RunSummaryText)); }
        partial void OnAnalyzeLevel2Changed(bool value) { OnPropertyChanged(nameof(PlannedCasesText)); OnPropertyChanged(nameof(RunSummaryText)); }

        internal GroupSettlementWithBeamCaseResult ToCaseResult(string label, ResultCaseIdentity? caseKey,
            Dictionary<int, double> ppi, IterativeBeamSettlementResult sr)
        {
            var caseResult = new GroupSettlementWithBeamCaseResult
            {
                LoadCaseName = label,
                CaseKey = caseKey,
                IsConverged = sr.Converged,
                Failure = sr.Failure,
                IterationCount = sr.IterationCount,
                FinalResidual = sr.FinalResidual,
                ConvergedRectLoads = [.. sr.ConvergedRectLoads.Select(r => r.Clone())],
                NodeResults = new ObservableCollection<FEM.VerticalBeamNodeResult>(sr.NodeResults),
                BeamResults = new ObservableCollection<FEM.VerticalBeamBeamResult>(sr.BeamResults),
                IterationLog = new List<string>(sr.Log),
            };

            foreach (var pile in InputModel.PileLayoutItems)
            {
                int pileNo = pile.PileNo;
                double inputLoad = ppi.TryGetValue(pileNo, out double pp) ? pp : 0;
                // 解析が返さなかった値は 0 で埋めない (0 kN・0 mm と読めて、本当に 0 の結果と区別できない)。
                // 欠けた杭は NaN にして記録し、確定を止める (SaveAndClose)
                bool hasReaction = sr.PileReactions.TryGetValue(pileNo, out double reaction);
                bool hasBeam = sr.BeamSettlement.TryGetValue(pileNo, out double s2_m);
                bool hasGround = sr.SteinbrennerSettlement.TryGetValue(pileNo, out double s1_m);
                bool hasSingle = sr.SinglePileSettlement.TryGetValue(pileNo, out double ss_m);
                bool hasSpring = sr.SpringStiffness.TryGetValue(pileNo, out double k);
                bool missing = !(hasReaction && hasBeam && hasGround && hasSingle && hasSpring);
                if (missing)
                {
                    caseResult.MissingPileNos.Add(pileNo);
                    if (!hasReaction) reaction = double.NaN;
                    if (!hasBeam) s2_m = double.NaN;
                    if (!hasGround) s1_m = double.NaN;
                    if (!hasSingle) ss_m = double.NaN;
                    if (!hasSpring) k = double.NaN;
                }

                caseResult.PileResults.Add(new GroupSettlementWithBeamPileResult
                {
                    IsMissing = missing,
                    PileNo = pileNo,
                    X = pile.Point3D.X,
                    Y = pile.Point3D.Y,
                    InputLoad_kN = inputLoad,
                    Reaction_kN = reaction,
                    Settlement_mm = s2_m * 1000.0,
                    SteinbrennerSettlement_mm = s1_m * 1000.0,
                    SinglePileSettlement_mm = ss_m * 1000.0,
                    SpringStiffness_kN_per_m = k,
                });
            }

            return caseResult;
        }
    }

    public class GroupSettlementWithBeamPileResult : ObservableObject
    {
        public int PileNo { get; set; }
        /// <summary>この杭の結果 (反力・沈下・ばね剛性) の一部が解析から得られなかったか。欠けた値は NaN。</summary>
        public bool IsMissing { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double InputLoad_kN { get; set; }
        public double Reaction_kN { get; set; }

        /// <summary>杭頭の沈下 [mm] (基礎梁モデルの S2。単杭沈下＋群杭沈下の合計)。</summary>
        public double Settlement_mm { get; set; }

        /// <summary>群杭沈下 [mm] (スタインブレナー。再配分後の荷重で)。</summary>
        public double SteinbrennerSettlement_mm { get; set; }

        /// <summary>単杭沈下 [mm] (再配分後の杭頭荷重で、単杭沈下の荷重-沈下曲線から)。</summary>
        public double SinglePileSettlement_mm { get; set; }

        public double SpringStiffness_kN_per_m { get; set; }

        /// <summary>表の群杭沈下 (値が無い・旧方式の記録は「—」。NaN と出さない)。</summary>
        public string SteinbrennerSettlementText => MmText(SteinbrennerSettlement_mm);

        /// <summary>表の単杭沈下 (値が無い・旧方式の記録は「—」)。</summary>
        public string SinglePileSettlementText => MmText(SinglePileSettlement_mm);

        private static string MmText(double v)
            => double.IsFinite(v) ? v.ToString("F2", System.Globalization.CultureInfo.CurrentCulture) : "—";
    }

    public class GroupSettlementWithBeamCaseResult : ObservableObject
    {
        public string LoadCaseName { get; set; } = "";

        /// <summary>どの荷重ケース・組合せの結果か (記録へそのまま写す。照合は見出しの文字から読まない)。</summary>
        public ResultCaseIdentity? CaseKey { get; set; }
        public bool IsConverged { get; set; }

        /// <summary>
        /// 結果が欠けた杭 (反力・沈下・ばね剛性の一部を解析が返さなかった)。空でなければ確定しない。
        /// 以前は欠けた値を 0 で埋め、「反力 0 kN・沈下 0 mm」として保存し得た。
        /// </summary>
        public List<int> MissingPileNos { get; set; } = [];

        /// <summary>
        /// 解析に失敗した理由 (IterativeBeamSettlementResult.Failure)。null でなければ確定しない。
        /// 未収束 (確認のうえ確定できる) とは別に扱う。保存はしない (失敗したケースは確定させないので記録に残らない)。
        /// </summary>
        public string? Failure { get; set; }

        /// <summary>確定できるか (解析に失敗しておらず、杭の結果も欠けていない)。未収束は確認のうえ確定できるので含めない。</summary>
        public bool IsConfirmable => Failure == null && MissingPileNos.Count == 0;

        /// <summary>
        /// ケースの一覧に出す名前。失敗した・収束しなかった・結果が欠けたケースには印を付ける (一覧だけで分かるように)。
        /// 失敗したケースは「解析失敗」だけを出す (未収束・結果欠損はその結果で、重ねると原因が読み取りにくい)。
        /// </summary>
        public string DisplayName => LoadCaseName
            + (Failure != null ? " (解析失敗)"
                : (IsConverged ? "" : " (未収束)") + (MissingPileNos.Count > 0 ? " (結果欠損)" : ""));

        /// <summary>解析に失敗したときの注意 (画面に赤字で出す)。失敗していなければ空。</summary>
        public string FailureWarning => Failure == null ? ""
            : $"解析に失敗しました: {Failure} このケースは確定できません。";

        /// <summary>結果が欠けた杭の注意 (画面に赤字で出す)。無ければ空。失敗したケースは失敗の注意だけを出す。</summary>
        public string MissingWarning => MissingPileNos.Count == 0 || Failure != null ? ""
            : $"杭No.{string.Join(", ", MissingPileNos)} の結果が得られていません (0 として扱わず、このケースは確定できません)。";

        /// <summary>収束しなかったときの注意 (画面に赤字で出す)。収束していれば空。失敗したケースは失敗の注意だけを出す。</summary>
        public string ConvergenceWarning => IsConverged || Failure != null ? ""
            : "反復が収束していません。このケースの沈下量・コンタ図は設計値として使えません。最大反復回数・収束許容誤差を見直して再計算してください。";
        public int IterationCount { get; set; }
        public double FinalResidual { get; set; }
        public ObservableCollection<GroupSettlementWithBeamPileResult> PileResults { get; set; } = [];
        public ObservableCollection<RectLoad> ConvergedRectLoads { get; set; } = [];
        public ObservableCollection<FEM.VerticalBeamNodeResult> NodeResults { get; set; } = [];
        public ObservableCollection<FEM.VerticalBeamBeamResult> BeamResults { get; set; } = [];
        /// <summary>反復ログ (1 行/エントリ)。永続化用。</summary>
        public List<string> IterationLog { get; set; } = [];

        public double TotalInputLoad_kN => PileResults?.Sum(p => p.InputLoad_kN) ?? 0;
        public double TotalReaction_kN => PileResults?.Sum(p => p.Reaction_kN) ?? 0;
        public double BalanceDifference_kN => TotalReaction_kN - TotalInputLoad_kN;
        public double BalanceRatio => TotalInputLoad_kN != 0 ? TotalReaction_kN / TotalInputLoad_kN : 0;
        public double MaxSettlement_mm => PileResults?.DefaultIfEmpty(new GroupSettlementWithBeamPileResult())
                                                     .Max(p => p.Settlement_mm) ?? 0;
        public double MinSettlement_mm => PileResults?.DefaultIfEmpty(new GroupSettlementWithBeamPileResult())
                                                     .Min(p => p.Settlement_mm) ?? 0;
    }
}
