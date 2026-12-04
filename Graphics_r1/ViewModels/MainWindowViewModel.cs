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
using System.Globalization;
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
    /// <summary>
    /// キャンバス編集モード（基礎梁ビジュアル編集）
    /// </summary>
    public enum CanvasEditMode
    {
        /// <summary>通常モード（編集なし）</summary>
        None,
        /// <summary>ノード追加モード</summary>
        AddNode,
        /// <summary>要素追加モード（2クリック方式）</summary>
        AddElement,
        /// <summary>削除モード</summary>
        Delete
    }

    /// <summary>
    /// MainWindowViewModel — メイン画面の状態と操作。
    ///
    /// 大きいので <c>partial</c> で分けてあります。<b>探すときは名前で見当をつけてください。</b>
    ///
    /// <list type="table">
    /// <item><term>.cs（このファイル）</term><description>下位サービスの保持、UI 更新のまとめ、
    ///   ウィンドウを開く処理、解析実行前の確認、一般節点の編集</description></item>
    /// <item><term>.Constructor.cs</term><description>コンストラクタと購読の設定</description></item>
    /// <item><term>.DisplayOptions.cs</term><description>表示オプションと解析結果の選択</description></item>
    /// <item><term>.PropertyPanel.cs</term><description>選択したものの諸元を並べる</description></item>
    /// <item><term>.LoadSummary.cs</term><description>鉛直力の合計と転倒モーメント</description></item>
    /// <item><term>.Undo.cs</term><description>元に戻す / やり直す</description></item>
    /// <item><term>.DataGridEditing.cs</term><description>表の編集を受ける処理</description></item>
    /// <item><term>.GridAndLoads.cs</term><description>通り心・矩形荷重・沈下地層の編集</description></item>
        /// <item><term>.ImageExport.cs</term><description>モデル図の画像出力</description></item>
    /// <item><term>.BeamMaterialsAndSections.cs</term><description>基礎梁の材料と断面</description></item>
    /// <item><term>.ModelEditing.cs</term><description>杭・梁・節点の追加と削除</description></item>
    /// <item><term>.FileIO.cs</term><description>新規・開く・保存・書き出し</description></item>
    /// <item><term>.ReportProgress.cs</term><description>計算書の作成の進み具合と中止</description></item>
    /// <item><term>.Examples.cs</term><description>計算例の読み込み</description></item>
    /// <item><term>.ResultsWindows.cs</term><description>結果を見るウィンドウ</description></item>
    /// <item><term>.ToolWindowsAndMoveCopy.cs</term><description>道具のウィンドウと移動・複写</description></item>
    /// <item><term>.ResultSet.cs</term><description>解析結果の入れ物と、再解析が必要かの判断</description></item>
    /// <item><term>.SettlementStaleness.cs</term><description>沈下系の解析 (単杭・基礎梁考慮・群杭 2 種) ごとの「入力変更前の結果」の印と、解析どうしの依存</description></item>
    /// <item><term>.Workflow.cs</term><description>工程の帯 (入力 → 杭要素分割 → 解析 → 検定 → 計算書)</description></item>
    /// <item><term>.EvaluationColoring.cs</term><description>検定結果の色分け</description></item>
    /// <item><term>.ReportPreflight.cs</term><description>計算書を作る前の確認 (未実施の解析・古い結果・NG・判定できない項目)</description></item>
    /// <item><term>.DisplayPresets.cs</term><description>表示プリセット (表示の項目をまとめて切り替え・保存)</description></item>
    /// <item><term>.CameraViews.cs</term><description>視点の切り替え</description></item>
    /// <item><term>.SettlementGridCache.cs</term><description>沈下グリッドの描画キャッシュ</description></item>
    /// <item><term>.ConfirmDeleteAnalysisModel.cs</term><description>解析モデルを捨てる前の確認</description></item>
    /// <item><term>.Improvements.cs</term><description>速度改善のための細工</description></item>
    /// <item><term>.EditingTransactions.cs</term><description>入力の編集を 1 段の Undo にまとめる入口と、パネルの値の検査</description></item>
    /// <item><term>.IntersectionSearch.cs</term><description>基礎梁どうしの交点の探索 (分割の準備)</description></item>
    /// <item><term>.SplitValidation.cs</term><description>梁の分割・移動距離の入力の検査</description></item>
    /// </list>
    ///
    /// <b>この一覧は増えたら足すこと。</b> 名前と中身が合っていないと、
    /// 開いてみるまで何があるか分からなくなります（実際にそうなっていました）。
    /// </summary>
    public partial class MainWindowViewModel : ObservableObject
    {
        private readonly FileOperationService _fileOperationService;
        private readonly PileLayoutService _pileLayoutService;
        private readonly SettlementAnalysisService _settlementAnalysisService;
        private readonly AutoSaveService _autoSaveService;
        private readonly MruService _mruService;

        // アプリ全体のユーザー設定 (LocalAppData の PileDesign フォルダ内 user_settings.json)。
        // 下の保存オプションのプロパティが getter/setter で直接読み書きするため、
        // コンストラクタを待たずフィールド初期化子で生成する。
        private UserSettingsService _userSettingsService = new();

        private System.Windows.Threading.DispatcherTimer? _generateSoilPilesDebounceTimer;
        private bool _soilPilesGenerationPending = false;

        private static void Debounce(ref System.Windows.Threading.DispatcherTimer? timer, int milliseconds, Action action)
        {
            timer?.Stop();
            var localTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(milliseconds)
            };
            timer = localTimer;
            localTimer.Tick += (s, e) =>
            {
                localTimer.Stop();
                action();
            };
            localTimer.Start();
        }

        /// <summary>
        /// SoilPiles の生成をデバウンス付きでリクエストします。
        /// 短時間に複数回呼ばれても、最後の呼び出しから一定時間後に1回だけ実行されます。
        /// </summary>
        public void RequestGenerateSoilPiles()
        {
            if (IsElementSplit) return;
            _soilPilesGenerationPending = true;
            Debounce(ref _generateSoilPilesDebounceTimer, 50, () =>
            {
                if (_soilPilesGenerationPending)
                {
                    _soilPilesGenerationPending = false;
                    CurrentInputModel?.GenerateSoilPiles();
                }
            });
        }
        /// <summary>
        /// SoilPiles の生成を即座に実行します（デバウンスをスキップ）。
        /// 明示的に即時実行が必要な場合に使用します。
        /// </summary>
        public void GenerateSoilPilesImmediate()
        {
            // 保留中のデバウンスをキャンセル
            _generateSoilPilesDebounceTimer?.Stop();
            _generateSoilPilesDebounceTimer = null;
            _soilPilesGenerationPending = false;

            if (!IsElementSplit)
                CurrentInputModel?.GenerateSoilPiles();
        }

        // クラスの先頭付近のフィールドに追加（既存のフィールドの近くに）
        private System.Windows.Threading.DispatcherTimer? _updateWindowDebounceTimer;
        private bool _updateWindowPending = false;
        /// <summary>
        /// ウィンドウ更新をデバウンス付きでリクエストします。
        /// 短時間に複数回呼ばれても、最後の呼び出しから一定時間後に1回だけ実行されます。
        /// </summary>


        public void RequestUpdateWindow()
        {
            _updateWindowPending = true;
            Debounce(ref _updateWindowDebounceTimer, 30, () =>
            {
                if (_updateWindowPending)
                {
                    _updateWindowPending = false;
                    UpdateWindowAction?.Invoke();
                }
            });
        }

        /// <summary>
        /// ウィンドウ更新を即座に実行します（デバウンスをスキップ）。
        /// ダイアログを閉じた後など、即時更新が必要な場合に使用します。
        /// </summary>
        public void UpdateWindowImmediate()
        {
            // 保留中のデバウンスをキャンセル
            _updateWindowDebounceTimer?.Stop();
            _updateWindowDebounceTimer = null;
            _updateWindowPending = false;

            UpdateWindowAction?.Invoke();
        }

        /// <summary>
        /// UI更新を一元的に通知します。
        /// </summary>
        /// <param name="immediate">即座に実行するか（デフォルト: false、デバウンス付き）</param>
        private void NotifyUIChanged(bool immediate = false)
        {
            if (immediate)
                UpdateWindowImmediate();
            else
                RequestUpdateWindow();
        }

        /// <summary>
        /// DataGridセルエディット完了時の共通処理
        /// バインディング更新とUI更新を一元的に処理します。
        /// </summary>
        /// <param name="e">DataGridセルエディットイベント引数</param>
        /// <param name="customAction">追加のカスタム処理（オプション）</param>
        /// <returns>Commitアクションの場合true、それ以外false</returns>
        /// <param name="scope">
        /// この編集がどの解析に効くか。群杭沈下の入力だけを扱う DataGrid は
        /// <see cref="AnalysisInputScope.Settlement"/> を渡す (水平解析の結果を陳腐化させない)。
        /// </param>
        private bool HandleDataGridCellEditEnding(DataGridCellEditEndingEventArgs e,
            Action customAction = null,
            bool useDebouncedUndo = false,
            [System.Runtime.CompilerServices.CallerMemberName] string? undoDescription = null,
            AnalysisInputScope scope = AnalysisInputScope.All)
        {
            if (e.EditAction == DataGridEditAction.Commit)
            {
                if (useDebouncedUndo)
                {
                    // 連続編集を 1 手にまとめる経路 (変更前だけを積み、まとめ終わりで変更後を積む)
                    SaveUndoStateDebounced(scope, undoDescription);
                    e.EditingElement.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                    customAction?.Invoke();
                    NotifyUIChanged();
                    return true;
                }

                // 変更の前後を 1 手として積む (他の編集と同じ CaptureInputEdit / CompleteInputEdit)。
                // 以前は変更前の状態だけを積んでいたので、Ctrl+Y で最後の編集に戻らず、続けて 2 つ編集してから
                // Ctrl+Z を押すと 2 つとも消えた (変更後が履歴に無く、次の編集の「変更前」でしか残らなかった)。
                var before = CaptureInputEdit();

                // バインディングソースの更新
                var binding = e.EditingElement.GetBindingExpression(TextBox.TextProperty);
                binding?.UpdateSource();

                // カスタム処理の実行
                customAction?.Invoke();

                // UI更新
                NotifyUIChanged();

                // 文字の欄はここで値が入っている。チェックボックス・コンボの欄は、DataGrid がこのあと値を書くので、
                // 書き終えてから変更後を取る
                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                if (e.EditingElement is TextBox || dispatcher == null)
                    CompleteInputEdit(before, undoDescription, scope);
                else
                    dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                        new Action(() => CompleteInputEdit(before, undoDescription, scope)));

                return true;
            }
            return false;
        }

        /// <summary>
        /// ダイアログウィンドウを開く共通処理（Undo保存付き）
        /// </summary>
        /// <typeparam name="TViewModel">ViewModelの型</typeparam>
        /// <typeparam name="TWindow">Windowの型</typeparam>
        /// <param name="postDialogAction">ダイアログ終了後のカスタム処理（オプション）</param>
        /// <param name="undoDescription">
        /// メイン画面の Undo 履歴に残す説明。渡すと、ダイアログを閉じたあとに 1 段積む。
        /// 省略すると<b>そのダイアログの編集はメイン画面の Ctrl+Z で戻せない</b>ので、
        /// 入力を編集するウィンドウでは必ず渡すこと (現在は 5 つとも渡している)。
        /// ※ 以前はここに「未使用」と書いてあったが、DeepCopy の高速化 (2026-05-25) で
        ///    Undo の記録が復活しており、実装と正反対になっていた。
        /// </param>
        /// <summary>
        /// ダイアログが何か適用したか。
        ///
        /// <see cref="IDialogAppliedState"/> を実装していないダイアログは従来どおり
        /// 「編集されたかもしれない」扱いにする (安全側)。
        /// </summary>
        internal static bool DialogAppliedChanges(object? dialogViewModel)
            => dialogViewModel is not IDialogAppliedState state || state.AppliedChanges;

        private void OpenDialogWindowWithUndo<TViewModel, TWindow>(Action postDialogAction = null, string? undoDescription = null)
            where TViewModel : ObservableObject
            where TWindow : Window, new()
        {
            // 「入力が変更されています。再解析が必要です」の状態を控えておく。
            // ダイアログが何も適用しなかった (キャンセル) 場合に戻すため。
            bool changedBefore = InputChangedSinceAnalysis;
            // 杭断面ウィンドウの材料モデルのオプションは、確定を待たずに基本設定へ直接書かれる (曲線を見ながら効きを確かめるため)。
            // 外側のウィンドウをキャンセルしても戻らないので、変わっていれば「適用した」として扱う。
            // 以前はキャンセルで「再解析が必要」の印を開く前に戻し、オプションは変わったまま帯だけが消えていた
            string optionsBefore = ConcreteModelOptions.Signature();

            // ダイアログを開く
            var dialogViewModel = OpenDialogWindow<TViewModel, TWindow>(this);

            bool applied = DialogAppliedChanges(dialogViewModel)
                || ConcreteModelOptions.Signature() != optionsBefore;

            if (applied)
            {
                MarkPossiblyEdited();
            }

            // 追加処理の実行
            postDialogAction?.Invoke();

            // ダイアログ閉じた後 (Save or Cancel) に undo state を push して、
            // メイン画面 Undo でダイアログ前の状態に戻れるようにする。
            // Cancel の場合は CurrentInputModel が変わっていないため、直前の history entry と
            // 重複するが副作用は無い (一回 Undo しても画面は変わらないだけ)。
            // 旧版は DeepCopy が 28s かかったため省略していたが、PileSection の重い computed
            // プロパティに [JsonIgnore] を付けた後は数百 ms 以下に短縮されており支障なし。
            if (!string.IsNullOrEmpty(undoDescription) && applied)
            {
                SaveUndoState(undoDescription);
            }

            if (!applied)
            {
                // SaveUndoState は全編集の集約点なので「再解析が必要」も立ててしまう。
                // 適用していないのだから、開く前の記録へ戻す
                // (キャンセルしたのに脚部に「再解析が必要です」が残っていた)。
                RestoreInputChangedSinceAnalysis(changedBefore);
            }
        }

        /// <summary>
        /// IsFrontPileフラグを選択されたアイテムに適用
        /// </summary>
        /// <param name="selectedItems">選択されたアイテムのリスト</param>
        /// <param name="isApplicable">各レベルの適用可否（4要素の配列）</param>
        /// <param name="values">各レベルの値（4要素の配列）</param>
        private static void ApplyIsFrontPileFlags(
            IEnumerable<PileLayoutDataItem> selectedItems,
            bool[] isApplicable,
            bool[] values)
        {
            for (int i = 0; i < 4; i++)
            {
                if (isApplicable[i])
                {
                    foreach (var item in selectedItems)
                    {
                        item.IsFrontPiles[i] = values[i];
                        // 以前は 1 つの一覧がレベル1・2 を兼ねていた。まとめて設定は両方に効かせる
                        if (item.IsFrontPilesLevel2 != null && i < item.IsFrontPilesLevel2.Count)
                            item.IsFrontPilesLevel2[i] = values[i];
                    }
                }
            }
        }

        // JsonSerializerOptions をキャッシュ
        // WriteIndented=false でシリアライズ時間 約 1/3、ファイルサイズ 約 50% 縮小
        // (デシリアライズ側はインデント有無に依存しないため、旧 indented ファイルもそのまま読込可能)
        private static readonly JsonSerializerOptions _jsonOptions = new()
        {
            WriteIndented = false,
            ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.Preserve,
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
        };

        // 解析結果 (AnaModel の節点/梁結果, VerticalBeamCaseResults) を保存に含めるか。
        // 手動保存・自動保存それぞれで独立に選択できる (オプションタブのチェックボックス)。
        //
        // 手動保存は既定 ON: 開き直したときに再計算なしで前回結果を確認できるのを標準とする。
        // 自動保存は既定 OFF: 定期実行なので ON だと数十 MB の書込が繰り返し発生する。
        // どちらもファイルが肥大する場合があるため OFF に切り替えられる。

        // 値はユーザー設定ファイルに永続化する (起動のたびに OFF へ戻らない)。
        // バッキングフィールドを置かず UserSettings を直接読み書きするのは、
        // 「画面の状態」と「保存された設定」の二重管理でずれるのを防ぐため。

        // 手動保存 (Ctrl+S / 名前を付けて保存) に解析結果を含めるか
        public bool IsSaveAnalysisResultsManual
        {
            get => _userSettingsService.Settings.IsSaveAnalysisResultsManual;
            set
            {
                if (_userSettingsService.Settings.IsSaveAnalysisResultsManual == value) return;
                _userSettingsService.Settings.IsSaveAnalysisResultsManual = value;
                if (!_userSettingsService.Save())
                    ReportUserSettingsSaveFailed("「手動保存に解析結果も含める」を変更しました");
                OnPropertyChanged();
            }
        }

        // 自動保存に解析結果を含めるか (定期保存のため既定 OFF 推奨。ON だと毎回数秒・大容量書込)
        public bool IsSaveAnalysisResultsAutoSave
        {
            get => _userSettingsService.Settings.IsSaveAnalysisResultsAutoSave;
            set
            {
                if (_userSettingsService.Settings.IsSaveAnalysisResultsAutoSave == value) return;
                _userSettingsService.Settings.IsSaveAnalysisResultsAutoSave = value;
                if (!_userSettingsService.Save())
                    ReportUserSettingsSaveFailed("「自動保存に解析結果も含める」を変更しました");
                OnPropertyChanged();
            }
        }

        private double _rightBlankWidthPx = 100.0;
        public double RightBlankWidthPx
        {
            get => _rightBlankWidthPx;
            set
            {
                if (Math.Abs(_rightBlankWidthPx - value) < double.Epsilon) return;
                _rightBlankWidthPx = value;
                OnPropertyChanged(nameof(RightBlankWidthPx));
                // スライダー変更時に再描画
                UpdateCanvas3DAction?.Invoke();
            }
        }

        // 追加: コマンド更新一括ヘルパ
        private void RaiseAllCommandsCanExecute()
        {
            // リフレクションで "Command" で終わるすべてのコマンドプロパティを列挙し、
            // CommunityToolkit の IRelayCommand は NotifyCanExecuteChanged() を呼び、
            // 自前 RelayCommand 等は RaiseCanExecuteChanged() を呼び出す。
            var props = this.GetType()
                .GetProperties(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                .Where(p => p.Name.EndsWith("Command", StringComparison.Ordinal))
                .Where(p => typeof(ICommand).IsAssignableFrom(p.PropertyType));

            foreach (var p in props)
            {
                try
                {
                    if (p.GetValue(this) is not ICommand cmdObj) continue;

                    // CommunityToolkit の IRelayCommand を優先して扱う
                    if (cmdObj is CommunityToolkit.Mvvm.Input.IRelayCommand toolkitCmd)
                    {
                        toolkitCmd.NotifyCanExecuteChanged();
                        continue;
                    }

                    // 自前 RelayCommand の RaiseCanExecuteChanged() を探して呼び出す
                    var raiseMethod = cmdObj.GetType().GetMethod("RaiseCanExecuteChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    if (raiseMethod != null)
                    {
                        raiseMethod.Invoke(cmdObj, null);
                        continue;
                    }

                    // 互換性のため NotifyCanExecuteChanged メソッドも試す（まれなケース）
                    var notifyMethod = cmdObj.GetType().GetMethod("NotifyCanExecuteChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                    notifyMethod?.Invoke(cmdObj, null);
                }
                catch
                {
                    // 個別コマンドの状態更新で例外が起きても他は続行する
                }
            }
        }

        private InputModel? _currentInputModel;
        public InputModel? CurrentInputModel
        {
            get => _currentInputModel;
            set
            {
                // 差し替え前のモデルから購読を外す。外さないと、捨てたはずのモデルの編集で
                // 集計が走り続け、そのモデルも解放されない。
                var previous = _currentInputModel;

                // SetProperty は ObservableObject のユーティリティ（CommunityToolkit）
                if (SetProperty(ref _currentInputModel, value))
                {
                    Common.AxialForceModeContext.IsVariationMode = value?.IsAxialForceVariationMode ?? false;
                    RaiseAxialForceModeChanged();
                    if (previous?.PileLayoutItems is { } previousPiles)
                    {
                        previousPiles.CollectionChanged -= PileLayoutItems_CollectionChanged;
                        foreach (var pile in previousPiles)
                            pile.PropertyChanged -= PileLayoutItem_PropertyChanged;
                    }

                    // VM 再アタッチなどはここで一度だけ行う
                    _currentInputModel?.AttachViewModel(this);

                    // PileLayoutItems の CollectionChanged を再購読
                    if (_currentInputModel?.PileLayoutItems is { } piles)
                    {
                        piles.CollectionChanged -= PileLayoutItems_CollectionChanged;
                        piles.CollectionChanged += PileLayoutItems_CollectionChanged;

                        // 既存の杭の PropertyChanged も購読する。
                        // 杭ごとの購読は「コレクションに追加されたとき」にしか張られないので、
                        // ファイル読込や Undo でコレクションごと差し替わると、
                        // 中身が入った状態で購読の無い杭が残る。そうなると軸力や座標を編集しても
                        // ΣVL・転倒モーメントの表示が古いままになる (基礎梁は同じ理由で下に張り直している)。
                        foreach (var pile in piles)
                        {
                            pile.PropertyChanged -= PileLayoutItem_PropertyChanged;
                            pile.PropertyChanged += PileLayoutItem_PropertyChanged;
                        }
                    }

                    // 基礎梁の CollectionChanged 再購読 → 基礎梁考慮沈下解析ボタンの活性化条件再評価
                    // FoundationBeamInput.Beams 自体が新インスタンスで置換された場合 (例題の読込や
                    // ファイルの読込など) にも再購読するため、Input 側の PropertyChanged も併せて監視する
                    if (_currentInputModel?.FoundationBeamInput is { } fbInput)
                    {
                        fbInput.PropertyChanged -= FoundationBeamInput_PropertyChanged;
                        fbInput.PropertyChanged += FoundationBeamInput_PropertyChanged;
                        if (fbInput.Beams is { } beams)
                        {
                            beams.CollectionChanged -= FoundationBeams_CollectionChanged;
                            beams.CollectionChanged += FoundationBeams_CollectionChanged;
                            // 既存梁要素の PropertyChanged を購読 (β / Width / NodeI_Id 等の変更で
                            // 反復解析結果が無効になるため自動破棄するために必要)
                            foreach (var beam in beams)
                            {
                                beam.PropertyChanged -= FoundationBeam_PropertyChanged;
                                beam.PropertyChanged += FoundationBeam_PropertyChanged;
                            }
                        }
                    }

                    // LoadCases/LoadCombinations の CollectionChanged も再購読 + コンボボックス再構築。
                    // LoadCaseWindow.Save / Undo/Redo / ファイルロード で LoadCombinations は新インスタンス
                    // に置換されるため、コンストラクタ時点の subscription だけだとメイン画面の組合せ
                    // ComboBox が古い (1 件しか出ない等) 状態のままになる。
                    if (_currentInputModel?.LoadCasesInput != null)
                    {
                        SubscribeLoadCaseApplicabilityChanged();
                        UpdateLoadCaseOption();
                        UpdateLoadCombinationOption();
                    }

                    // 群杭沈下 (PileGroupSettlement) の PropertyChanged も再購読。
                    // CurrentInputModel 置換でこれも新インスタンスになるため、再アタッチしないと
                    // 沈下コンターキャッシュ無効化・荷重面標高/LoadingType の UI プロキシ更新が止まる。
                    SubscribeSettlementChanged();
                    NotifyEmbedmentInputs();

                    // 注: UpdateWindowImmediate() はここでは呼ばない。
                    // 全ての代入元（ファイル読込、Undo/Redo等）がフラグリセット後に
                    // 明示的に UpdateWindowImmediate() を呼ぶため、ここで呼ぶと
                    // 不完全な状態での二重描画になる。
                    RaiseAllCommandsCanExecute();

                    OnPropertyChanged(nameof(CurrentInputModel));
                    OnPropertyChanged(nameof(PileCountText));
                    OnPropertyChanged(nameof(AnalysisStatusText));
            OnPropertyChanged(nameof(AnalysisStatusItems));
                }
            }
        }

        // 修正例: CurrentFilePath
        private string? _currentFilePath;

        public string? CurrentFilePath
        {
            get => _currentFilePath;
            set
            {
                if (SetProperty(ref _currentFilePath, value))
                {
                    // ログに添えるモデルの識別子 (場所そのものではなく、その SHA-256 の先頭 8 桁)
                    PileDesign.Common.ModelIdentity.SetFromPath(value);
                    Serilog.Log.Information("[モデル] 識別子 {Model} のモデルを扱います", PileDesign.Common.ModelIdentity.Current);
                    // 実ファイルへの保存/読込が確定した時点で例題名は不要 (タイトルバー優先順位的にも下位扱い)
                    if (!string.IsNullOrEmpty(value))
                        _loadedExampleName = null;
                    RaiseAllCommandsCanExecute();
                    OnPropertyChanged(nameof(WindowTitle));
                }
            }
        }

        // 計算例ロード時にタイトルバーへ表示する例題名 (保存またはファイルロードでクリア)
        private string? _loadedExampleName;
        public string? LoadedExampleName
        {
            get => _loadedExampleName;
            set
            {
                if (SetProperty(ref _loadedExampleName, value))
                    OnPropertyChanged(nameof(WindowTitle));
            }
        }

        // アセンブリからバージョン文字列を取得
        // 版の求め方は Common.AppInfo に 1 つだけ置く (解析の条件の記録・計算書も同じ値を使う)
        private static readonly string _appVersion = PileDesign.Common.AppInfo.Version;

        /// <summary>アプリケーションバージョン（他のクラスからも参照可能）</summary>
        public static string AppVersion => _appVersion;

        // ウィンドウタイトル（ファイル名表示）
        // 優先順位: 保存ファイル名 > 計算例名 > [新規]
        public string WindowTitle
        {
            get
            {
                const string appName = "杭基礎検討プログラム";
                string ver = $"v{_appVersion}";
                if (!string.IsNullOrEmpty(CurrentFilePath))
                    return $"{appName} {ver} - {System.IO.Path.GetFileName(CurrentFilePath)}";
                if (!string.IsNullOrEmpty(_loadedExampleName))
                    return $"{appName} {ver} - [{_loadedExampleName}]";
                return $"{appName} {ver} - [新規]";
            }
        }

        // 修正例: Canvas3DLayout
        private Canvas? _canvas3DLayout;

        public Canvas? Canvas3DLayout
        {
            get => _canvas3DLayout;
            set => SetProperty(ref _canvas3DLayout, value);
        }

        /// <summary>
        /// 計算書の表紙に入れるモデル図をキャプチャしている間だけ true。
        ///
        /// SetCt の自動上書きを飛ばすほか、<b>解析結果の描画も外す</b>
        /// (応力ダイアグラム・変形後形状・沈下グリッド・検定比の色分け)。
        /// 表紙の図は「モデル図」なので、結果が重なった図をそこに載せない。
        /// 表示の設定そのものは書き換えない (書き換えると利用者の画面が動く)。
        /// </summary>
        public bool IsCapturingForExport { get; set; }

        private Action? _updateWindowAction;

        // 修正例: アクションをプロパティ化（必要なら）
        public Action? UpdateWindowAction
        {
            get => _updateWindowAction;
            set => SetProperty(ref _updateWindowAction, value);
        }

        /// <summary>
        /// マウスを近づけたときだけ出る目印を消す (結果ツールチップのサンプル位置マーカー)。
        ///
        /// この目印は Canvas の子として直接置かれ、再描画では消えない。
        /// そのため計算書の表紙をキャプチャすると、直前にカーソルがあった位置の
        /// 赤い丸がモデル図に写り込む。キャプチャの前に View 側で消してもらう。
        /// </summary>
        public Action? HideTransientOverlaysAction { get; set; }

        private Action? _updateCanvas3DAction;
        public Action? UpdateCanvas3DAction
        {
            get => _updateCanvas3DAction;
            set => SetProperty(ref _updateCanvas3DAction, value);
        }



        [RelayCommand]
        private void ComboBox3DAnalysisResultContent_OnSelectionChanged(SelectionChangedEventArgs e)
        {
            UpdateWindowImmediate(); // デリゲートを通じてコードビハインドのメソッドを呼び出す
        }

        [RelayCommand]
        private void ComboBox3DLabelSize_OnSelectionChanged(SelectionChangedEventArgs e)
        {
            UpdateCanvas3DAction?.Invoke(); // デリゲートを通じてコードビハインドのメソッドを呼び出す
        }



        // メインと別の STA UI スレッドで動かす補助ウィンドウのホスト。
        // これにより、メイン側の ShowDialog()（モーダル）中でも対象ウィンドウをスクロール・クリックできる。
        private sealed class SeparateUiWindowHost
        {
            public Window? Window;
            public System.Windows.Threading.Dispatcher? Dispatcher;
            public System.Threading.Thread? Thread;
            public readonly object Lock = new();
        }

        private static readonly SeparateUiWindowHost _helpWindowHost = new();
        private static readonly SeparateUiWindowHost _helpChatWindowHost = new();
        private static readonly SeparateUiWindowHost _verificationWindowHost = new();
        private static readonly SeparateUiWindowHost _shortcutKeysWindowHost = new();

        // 旧参照を維持（キーダウン等の外部参照で存在すれば使う）
        private static HelpWindow? _helpWindow => _helpWindowHost.Window as HelpWindow;
        private static VerificationWindow? _verificationWindow => _verificationWindowHost.Window as VerificationWindow;
        private static PileDesign.Views.ShortcutKeysWindow? _shortcutKeysWindow => _shortcutKeysWindowHost.Window as PileDesign.Views.ShortcutKeysWindow;


        [RelayCommand]
        private void Undo()
        {
            _undoManager.UndoSnapshot();
            // 控えを写せなければ入力は差し替えない。履歴の位置も元へ戻す (位置だけ動いて入力が食い違わないように)
            if (!ApplyCurrentUndoSnapshot()) _undoManager.RedoSnapshot();
        }

        /// <summary>
        /// UndoManager の CurrentState を取り込んで CurrentInputModel を再構築する。
        /// Undo / Redo 共通処理 + D.16 HistoryPanel からの任意ジャンプにも使う。
        /// </summary>
        /// <returns>差し替えたら true。控えを写せなければ入力を変えずに false (呼び出し側が履歴の位置を戻す)。</returns>
        public bool ApplyCurrentUndoSnapshot()
        {
            if (_undoManager.CurrentState is InputModel state)
            {
                // 沈下の結果は入力ではないので Undo で巻き戻さない。
                // DeepCopy は結果を複製しない ([JsonIgnore]) ため、持ち越さないと
                // 「入力を 1 つ直して戻したら沈下の結果が消えた」になる。
                var settlementResult = CurrentInputModel?.PileGroupSettlement?.Result;

                InputModel restored;
                try
                {
                    restored = state.CopyForHistory();
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "元に戻す: 控えの入力を写せませんでした");
                    MessageService.Show("控えの入力を写せなかったため、元に戻す (やり直す) 操作を取りやめました。入力は変わっていません。",
                        "元に戻す", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
                CurrentInputModel = restored;
                CurrentInputModel.AttachViewModel(this);
                // 「杭要素分割済み」の印も、その状態を積んだときのものに戻す (土層-杭セットと食い違わせない)
                if (RememberedElementSplit(state) is bool split)
                {
                    IsElementSplit = split;
                    if (split)
                    {
                        // 分割済みの土層-杭セットを、差し替えで頼まれた作り直しで上書きしない
                        _generateSoilPilesDebounceTimer?.Stop();
                        _generateSoilPilesDebounceTimer = null;
                        _soilPilesGenerationPending = false;
                    }
                }
                // 材料モデルの選択 (基本設定) は、解析が静的な設定 (ConcreteModelOptions) から読む。入力を戻したら合わせ直す。
                // 以前はファイルの読込でだけ合わせており、基本設定の変更を Undo すると、画面は戻るのに解析は変更後の設定のまま走った
                ApplyConcreteModelOptions();
                if (settlementResult != null && CurrentInputModel.PileGroupSettlement != null)
                    CurrentInputModel.PileGroupSettlement.Result = settlementResult;

                NotifyUIChanged(immediate: true);
                OnPropertyChanged(nameof(CurrentInputModel));

                // Undo/Redo 後に SelectedItemProperties が古いインスタンスを参照したままに
                // ならないよう、現在の選択状態に基づいてプロパティパネルを再構築する。
                // (DeepCopy で杭/梁等のインスタンスが入れ替わるため必須)
                UpdatePropertyPanel();
            }
            RaiseUndoStateChanged();

            // 解析したときと同じ入力へ戻ったら「再解析が必要」を降ろし、違う入力へ移ったら立てる (中身で判定)
            RecheckInputAgainstAnalysis();
            return true;
        }

        /// <summary>D.16 HistoryPanel が UndoManager 参照を取得するためのアクセサ。</summary>
        public Common.Undo.UndoManager UndoManager => _undoManager;

        /// <summary>基礎梁コレクション変更時のハンドラ (基礎梁考慮沈下解析ボタン活性化条件・荷重タイプ ComboBox の再評価)。</summary>
        private void FoundationBeams_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            OpenVerticalBeamCalculationCommand?.NotifyCanExecuteChanged();
            OpenGroupSettlementWithBeamWindowCommand?.NotifyCanExecuteChanged();
            // 個別矩形（基礎梁考慮）の表示可否は基礎梁の有無に連動するため再評価
            OnPropertyChanged(nameof(AvailableLoadingTypeOptions));

            // 追加・削除された梁要素の PropertyChanged 購読を更新
            if (e.OldItems != null)
            {
                foreach (var item in e.OldItems)
                {
                    if (item is Models.InputData.FoundationBeam b)
                        b.PropertyChanged -= FoundationBeam_PropertyChanged;
                }
            }
            if (e.NewItems != null)
            {
                foreach (var item in e.NewItems)
                {
                    if (item is Models.InputData.FoundationBeam b)
                    {
                        b.PropertyChanged -= FoundationBeam_PropertyChanged;
                        b.PropertyChanged += FoundationBeam_PropertyChanged;
                    }
                }
            }
            // Reset の場合は全要素を再購読
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset
                && CurrentInputModel?.FoundationBeamInput?.Beams is { } resetBeams)
            {
                foreach (var beam in resetBeams)
                {
                    beam.PropertyChanged -= FoundationBeam_PropertyChanged;
                    beam.PropertyChanged += FoundationBeam_PropertyChanged;
                }
            }

            // 基礎梁の変更で 反復解析結果が無効になるため自動破棄 + トースト通知
            // (梁要素の編集中は CollectionChanged が頻繁に発火するため
            //  ダイアログでなくトーストで通知)
            if (HasGroupSettlementBeamAwareCases)
            {
                InvalidateBeamAwareResultsSilently("基礎梁の変更により、群杭沈下解析（基礎梁あり）の結果を破棄しました。");
            }
        }

        /// <summary>
        /// 基礎梁の個別プロパティ (β/Width/NodeI_Id 等) 変更時に
        /// 反復解析結果を破棄して通知する。
        /// 解析後に書き込まれる結果プロパティ (MemberAngle 等) は無視。
        /// </summary>
        private void FoundationBeam_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // 解析結果として書き込まれるプロパティは無視 (解析自身が結果を破棄しないため)
            if (e.PropertyName == nameof(Models.InputData.FoundationBeam.MemberAngle))
                return;
            // ComboBox SelectedValuePath 用の派生キーは Type/Id 変更時にも別途発火するためスキップ
            if (e.PropertyName == nameof(Models.InputData.FoundationBeam.NodeI_Key)
                || e.PropertyName == nameof(Models.InputData.FoundationBeam.NodeJ_Key))
                return;
            // 選択・表示の切り替えは入力の変更ではない。以前は梁をクリックしただけで基礎梁ありの結果を捨てていた
            if (e.PropertyName == nameof(Models.InputData.FoundationBeam.IsSelected)
                || e.PropertyName == nameof(Models.InputData.FoundationBeam.IsVisible))
                return;

            if (HasGroupSettlementBeamAwareCases)
            {
                InvalidateBeamAwareResultsSilently("基礎梁の変更により、群杭沈下解析（基礎梁あり）の結果を破棄しました。");
            }
        }

        /// <summary>反復解析結果を確認なしで破棄 (杭軸力・基礎梁等の編集連動用)。</summary>
        private void InvalidateBeamAwareResultsSilently(string toastMessage)
        {
            var pgs = CurrentInputModel?.PileGroupSettlement;
            if (pgs?.CaseRecords == null) return;
            var doomed = pgs.CaseRecords.Where(r => r.IsBeamAware).ToList();
            if (doomed.Count == 0) return;
            // 結果の中身は書き換えず、除いた新しい結果に差し替える (実行ごとに固定)
            pgs.Result = pgs.Result.Without(doomed);
            EnsureSettlementResultSharedWithSnapshot();

            // ActiveCase が無効なら -1
            if (pgs.ActiveLoadingType == "個別矩形（基礎梁考慮）")
            {
                pgs.ActiveCaseIndex = -1;
                pgs.SettlementGridData = [];
                if (CurrentInputModel?.PileLayoutItems != null)
                    foreach (var pile in CurrentInputModel.PileLayoutItems) pile.NotifyGroupPileSettlementChanged();
            }
            OnPropertyChanged(nameof(HasGroupSettlementCaseRecords));
            OnPropertyChanged(nameof(HasGroupSettlementBeamAwareCases));
            OnPropertyChanged(nameof(IsGroupSettlementActiveCaseBeamAware));
            OnPropertyChanged(nameof(AvailableActiveLoadingTypes));
            OnPropertyChanged(nameof(GroupSettlementRouteOptions));
            OnPropertyChanged(nameof(GroupSettlementRouteSelector));
            OnPropertyChanged(nameof(HasAnyAnalysisResult));
            OnPropertyChanged(nameof(AnalysisStatusText));
            OnPropertyChanged(nameof(AnalysisStatusItems));
            UpdateCanvas3DAction?.Invoke();
            ShowToast(toastMessage);
        }

        /// <summary>FoundationBeamInput の Beams プロパティ自体が置換された場合の再購読。</summary>
        private void FoundationBeamInput_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(Models.InputData.FoundationBeamInput.Beams)) return;
            if (CurrentInputModel?.FoundationBeamInput?.Beams is { } beams)
            {
                beams.CollectionChanged -= FoundationBeams_CollectionChanged;
                beams.CollectionChanged += FoundationBeams_CollectionChanged;
                // 新コレクション内の各梁要素の PropertyChanged も再購読
                foreach (var beam in beams)
                {
                    beam.PropertyChanged -= FoundationBeam_PropertyChanged;
                    beam.PropertyChanged += FoundationBeam_PropertyChanged;
                }
            }
            OpenVerticalBeamCalculationCommand?.NotifyCanExecuteChanged();
            OpenGroupSettlementWithBeamWindowCommand?.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(AvailableLoadingTypeOptions));
            // 群杭荷重の「基礎梁:有/無」セレクタも基礎梁有無で内容が変わるため再評価
        }

        [RelayCommand]
        private void Redo()
        {
            _undoManager.RedoSnapshot();
            if (!ApplyCurrentUndoSnapshot()) _undoManager.UndoSnapshot();
        }

        // ウィンドウを開くメソッド
        private TViewModel OpenDialogWindow<TViewModel, TWindow>(MainWindowViewModel mainWindowViewModel)
            where TViewModel : ObservableObject
            where TWindow : Window, new()
        {
            var focusedElement = Keyboard.FocusedElement;
            if (focusedElement is TextBox)
            {
                Application.Current.MainWindow?.Focus();
                Application.Current.Dispatcher.Invoke(
                    System.Windows.Threading.DispatcherPriority.Background,
                    new Action(() => { }));
            }

            var viewModel = (TViewModel)Activator.CreateInstance(typeof(TViewModel), mainWindowViewModel);
            var window = new TWindow { DataContext = viewModel };

            var appMain = Application.Current?.MainWindow;
            if (appMain != null && appMain != window)
            {
                try { window.Owner = appMain; }
                catch (InvalidOperationException) { }
            }

            window.ShowDialog();

            // 変更: ダイアログ後は即時実行
            UpdateWindowImmediate();

            return viewModel;
        }

        // 基本設定ウィンドウを開くメソッド
        [RelayCommand]
        private void OpenFundamentalWindow()
        {
            OpenDialogWindowWithUndo<FundamentalViewModel, FundamentalWindow>(undoDescription: "基本設定 編集");
        }

        // プロジェクト情報ウィンドウを開くメソッド
        // (プロジェクト番号・名称と、計算書の標高表記に使う 標高記号 / Z=0 の標高)
        [RelayCommand]
        private void OpenProjectInfoWindow()
        {
            OpenDialogWindowWithUndo<ProjectInfoViewModel, ProjectInfoWindow>(undoDescription: "プロジェクト情報 編集");
        }

        // 荷重条件ウィンドウを開くメソッド
        [RelayCommand]
        public void OpenLoadCaseWindow()
        {
            OpenDialogWindowWithUndo<LoadCaseViewModel, LoadCaseWindow>(() =>
            {
                UpdateLoadCaseOption();
                UpdateLoadCombinationOption();
            }, undoDescription: "荷重ケース 編集");
        }

        // 地盤ウィンドウを開くメソッド
        [RelayCommand]
        public void OpenGroundWindow()
        {
            // ダイアログ前後で InputModel.GroundsInput のインスタンス列が変わったか判定する。
            // OnSave: Clear+Add で全インスタンスが入れ替わる → 変更ありと判定
            // OnCancel: 何もしない (インスタンス据え置き) → 変更なしと判定
            // 変更がない場合は IsElementSplit を保持し、SoilPiles 再生成も省略する。
            var prevInstances = CurrentInputModel?.GroundsInput?.ToArray() ?? Array.Empty<GroundInput>();

            OpenDialogWindowWithUndo<GroundLayerViewModel, GroundWindow>(() =>
            {
                var nowInstances = CurrentInputModel?.GroundsInput?.ToArray() ?? Array.Empty<GroundInput>();
                bool changed = nowInstances.Length != prevInstances.Length
                    || !nowInstances.Zip(prevInstances).All(p => ReferenceEquals(p.First, p.Second));
                if (!changed) return;

                // 地盤変更後は杭要素分割を再生成（地層境界の節点追加が必要）
                IsElementSplit = false;
                RequestGenerateSoilPiles();
            }, undoDescription: "地盤 編集");
        }

        // 基礎梁考慮 群杭沈下解析ウィンドウを開く (個別矩形（基礎梁考慮） モード用)
        [RelayCommand(CanExecute = nameof(CanOpenGroupSettlementWithBeamWindow))]
        public void OpenGroupSettlementWithBeamWindow()
        {
            var vm = new GroupSettlementWithBeamCalculationViewModel(this) { LoadSource = GroupSettlementBeamLoadSource };
            var win = new GroupSettlementWithBeamWindow
            {
                DataContext = vm,
                Owner = Application.Current?.MainWindow
            };
            win.ShowDialog();
            GroupSettlementBeamLoadSource = vm.LoadSource;
            if (vm.ReturnToInputsRequested)
                ActivateGroupSettlementInputTabAction?.Invoke(GroupSettlementInputTab.Analysis);
            // この画面で解析して保存したときだけ、結果を最新として記録し、解析結果の控えを取り直す (条件も記録する)。
            // 以前はどちらもしておらず、群杭沈下（基礎梁あり）だけを解き直しても「再解析が必要」が残り
            // (または別の解析の実行で消え)、計算書の「解析の実行条件」にも載らなかった。単杭沈下解析（基礎梁考慮）と同じ扱い
            if (vm.IsSaved)
            {
                MarkSettlementResultsCurrent(SettlementAnalyses.GroupWithBeam);
                CaptureAnalysisResultSet(vm.LastRunSettings);
            }
            // 保存して閉じた場合は VM 内で InputModel.PileGroupSettlement.CaseRecords が更新済み
            // ケース選択 ComboBox とバッジを再評価するため PropertyChanged を発火
            OnPropertyChanged(nameof(HasGroupSettlementCaseRecords));
            OnPropertyChanged(nameof(IsGroupSettlementActiveCaseBeamAware));
            OnPropertyChanged(nameof(HasGroupSettlementBeamAwareCases));
            OnPropertyChanged(nameof(HasAnyAnalysisResult));
            OnPropertyChanged(nameof(AnalysisStatusText));
            OnPropertyChanged(nameof(AnalysisStatusItems));
            OnPropertyChanged(nameof(AvailableActiveLoadingTypes));
            OnPropertyChanged(nameof(SelectedActiveLoadingType));
            OnPropertyChanged(nameof(GroupSettlementRouteSelector));

            // 反復解析が保存された場合、グリッド変位の自動表示のみ ON にする
            // (IsGroupPileSettlementAnalysisDone は一回解析専用フラグなので触らない。
            //  グリッド変位ボタンの IsEnabled は HasGroupSettlementCaseRecords にバインド)
            if (HasGroupSettlementBeamAwareCases)
            {
                IsGroupPileGridDeformationVisible = true;
                // 現在の SelectedLoadCaseName と保存ケース名が一致しなければコンタを表示しない
                // (例: 反復は VL ケースのみ保存、ユーザーは VL+E1 を選択中 → コンタは VL を選んだ時に表示)
                SyncGroupSettlementActiveCaseFromLoadCase(SelectedLoadCaseName);
            }
            // 沈下応力 が 解析結果 内容オプションに現れるよう再評価
            UpdateSettlementCategoriesPublic();
            // ログ・テーブル・グラフのコマンド有効状態を更新
            (OpenLogWindowCommand as CommunityToolkit.Mvvm.Input.IRelayCommand)?.NotifyCanExecuteChanged();
            (OpenTableWindowCommand as ToolkitRelayCommand)?.NotifyCanExecuteChanged();
            (OpenGraphWindowCommand as ToolkitRelayCommand)?.NotifyCanExecuteChanged();
            OpenPendingInputNavigation();
        }

        /// <summary>
        /// 基礎梁考慮群杭沈下解析ウィンドウを開けるか。
        /// 基礎梁が 1 件以上定義されていることが条件 (基礎梁が無いと反復解析が成立しない)。
        /// </summary>
        private bool CanOpenGroupSettlementWithBeamWindow()
            => (CurrentInputModel?.FoundationBeamInput?.Beams?.Count ?? 0) > 0;

        /// <summary>
        /// <summary>
        /// 基礎梁考慮以外の解析タイプの結果を CaseRecord として永続化する。
        /// 同じ LoadingType の既存レコードは置換、他タイプのレコードは保持。
        /// 単杭沈下・矩形荷重・グリッドコンタを 1 レコードにまとめ、ActiveLoadingType を更新する。
        /// </summary>
        private void UpsertNonBeamAwareCaseRecord(string loadingType,
            ObservableCollection<SettlementGridDataItem> gridData,
            Dictionary<int, double> pileSettlementsMm)
        {
            var pgs = CurrentInputModel?.PileGroupSettlement;
            if (pgs == null) return;

            var record = new GroupSettlementCaseRecord
            {
                LoadCaseName = "VL",
                CaseKey = ResultCaseIdentity.LongTerm(),
                LoadingType = loadingType,
                IsBeamAware = false,
                IsConverged = true,
                IterationCount = 0,
                FinalResidual = 0.0,
                RectLoads = new ObservableCollection<RectLoad>(
                    pgs.RectLoads?.Select(r => new RectLoad
                    {
                        X1 = r.X1, X2 = r.X2, Y1 = r.Y1, Y2 = r.Y2,
                        QA = r.QA, LinkedPileNo = r.LinkedPileNo,
                    }) ?? []),
                // 要素まで複製する (表示用の複製と同じインスタンスを共有しない)
                SettlementGridData = [.. (gridData ?? []).Select(g => g.Clone())],
                // 解析が返した値をそのまま持つ。以前は各杭の複製から拾い直しており、
                // 結果の正が入力側にある状態だった。
                PileSettlements_mm = new Dictionary<int, double>(pileSettlementsMm ?? []),
            };

            // 2 スロットモデル: 基礎梁無しスロットの既存 record (= IsBeamAware=false) を全削除し、
            // 今回の 1 件で置換。基礎梁有りスロット (IsBeamAware=true) は保持。
            // 結果は今回の実行の<b>新しい実体</b>にする (前の結果を持っている側を書き換えない)。
            // 表示するのは今回の実行 (ActiveLoadingType・表示中のケースもこの 1 件)
            var records = (pgs.CaseRecords ?? []).Where(r => r.IsBeamAware).ToList();
            records.Add(record);
            pgs.Result = pgs.Result.With(records, records.Count - 1, loadingType);
            EnsureSettlementResultSharedWithSnapshot();

            OnPropertyChanged(nameof(HasGroupSettlementCaseRecords));
            OnPropertyChanged(nameof(IsGroupSettlementActiveCaseBeamAware));
            OnPropertyChanged(nameof(HasGroupSettlementBeamAwareCases));
            OnPropertyChanged(nameof(AvailableActiveLoadingTypes));
            OnPropertyChanged(nameof(SelectedActiveLoadingType));
            OnPropertyChanged(nameof(GroupSettlementRouteOptions));
            OnPropertyChanged(nameof(GroupSettlementRouteSelector));
            OnPropertyChanged(nameof(HasAnyAnalysisResult));
            OnPropertyChanged(nameof(AnalysisStatusText));
            OnPropertyChanged(nameof(AnalysisStatusItems));
        }

        /// <summary>UpdateSettlementCategories を外部から呼ぶための薄いラッパ。</summary>
        public void UpdateSettlementCategoriesPublic()
        {
            // 既存の private 実装を呼びたいが、partial class なのでここからリフレクションなしで呼べる
            var method = typeof(MainWindowViewModel).GetMethod("UpdateSettlementCategories",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            method?.Invoke(this, null);
        }

        // 基礎梁入力ウィンドウは置かない。梁と基礎梁節点は主画面の「梁要素」タブと
        // 画面上の作図 (MainWindow.FoundationBeamEditing) で編集し、接続モード (剛体/剛床) は
        // 水平解析ウィンドウで選ぶ。専用の窓は 2026-02-14 にリボンのボタンだけが外され、
        // 窓・ViewModel・コマンドが 7 か月ぶん取り残されていたので 2026-09-18 に撤去した
        // (同じデータに編集経路が 2 つあると、片方だけ直して食い違う)。

        // ── 問題の場所の入力画面へ ──
        //
        // 解析前の検査で止めたとき、問題の場所 (杭体・地盤・荷重ケース・沈下用土層) の入力画面を開く。
        // 解析のウィンドウは開いたまま入力を直せない (要素分割が済んだ前提で開いている) ので、
        // 解析のウィンドウからは「閉じたあとに開く」ことだけを頼み、閉じたところでここが開く。

        /// <summary>解析のウィンドウから頼まれた、閉じたあとに開く入力画面の場所。</summary>
        internal PileDesign.Common.DiagnosticTarget? PendingInputNavigation { get; private set; }

        /// <summary>
        /// 入力画面を開くときに最初に選んでおく場所 (杭体・地盤の番号)。入力画面の ViewModel が作られるときに読む。
        /// 開いているあいだだけ立つ。
        /// </summary>
        internal PileDesign.Common.DiagnosticTarget? InputFocus { get; set; }

        /// <summary>頼まれたときに、場所の番号が指していた実体 (杭体・区間・地盤・土層)。開くときに同じかを確かめる。</summary>
        private object? _pendingNavigationSubject;

        internal void RequestInputNavigation(PileDesign.Common.DiagnosticTarget target)
        {
            PendingInputNavigation = target;
            _pendingNavigationSubject = SubjectOf(target);
        }

        /// <summary>
        /// 場所の番号が<b>いま</b>指している実体。杭体・区間・地盤・土層のときだけ (それ以外は null)。
        /// 番号は並び順なので、杭体・区間を足したり消したりすると同じ番号が別のものを指す。
        /// </summary>
        internal object? SubjectOf(PileDesign.Common.DiagnosticTarget target)
        {
            var input = CurrentInputModel;
            if (input == null) return null;
            return target.Kind switch
            {
                PileDesign.Common.DiagnosticTargetKind.PileBody => input.PileBodyAt(target.PileBodyNo ?? 0),
                PileDesign.Common.DiagnosticTargetKind.PileBodySegment =>
                    input.PileBodyAt(target.PileBodyNo ?? 0)?.PileBodySegments?.ElementAtOrDefault((target.SegmentNo ?? 0) - 1),
                PileDesign.Common.DiagnosticTargetKind.Ground => input.GroundAt(target.GroundNo ?? 0),
                PileDesign.Common.DiagnosticTargetKind.GroundLayer =>
                    input.GroundAt(target.GroundNo ?? 0)?.GroundLayers?.ElementAtOrDefault((target.LayerNo ?? 0) - 1),
                _ => null,
            };
        }

        /// <summary>
        /// 頼まれていた入力画面を開く (解析のウィンドウを閉じたあとに呼ぶ)。
        ///
        /// <para>頼んだときと番号が指す実体が変わっていたら (そのあいだに杭体・区間を足した・消したなど)、
        /// 違うものを選んで直させないよう、選ばずに開いて選び直しを促す。</para>
        /// </summary>
        internal void OpenPendingInputNavigation()
        {
            var target = PendingInputNavigation;
            var subject = _pendingNavigationSubject;
            PendingInputNavigation = null;
            _pendingNavigationSubject = null;
            if (target == null) return;
            if (!IsSameSubject(target, subject) && RelocateSubject(target, subject) is { } moved)
            {
                // 番号は変わったが同じものが残っている (前に杭体・区間を足した・並べ替えた)。いまの番号でそれを開く
                Serilog.Log.Information("[診断] {Before} は {After} に移っていたので、そちらを開きます", target.Label, moved.Label);
                MessageService.Show($"問題を見つけたあとに番号が変わったので、「{target.Label}」だったものを「{moved.Label}」として開きます。",
                    "入力画面を開く", MessageBoxButton.OK, MessageBoxImage.Information);
                OpenInputFor(moved);
                return;
            }
            if (!IsSameSubject(target, subject))
            {
                Serilog.Log.Information("[診断] {Target} の指す対象が変わっていたので、選ばずに入力画面を開きます", target.ToLogFields());
                MessageService.Show(DescribeChangedSubject(target), "入力画面を開く", MessageBoxButton.OK, MessageBoxImage.Information);
                OpenInputFor(target, focus: false);
                return;
            }
            OpenInputFor(target);
        }

        /// <summary>
        /// 控えた実体 (杭体・区間・地盤・土層) が、いまの入力のどこにあるかを探し、その番号の場所を返す。
        /// 番号は並び順なので、足した・並べ替えただけなら同じものが別の番号で残っている。消されていれば null。
        /// </summary>
        internal PileDesign.Common.DiagnosticTarget? RelocateSubject(PileDesign.Common.DiagnosticTarget target, object? subject)
        {
            var input = CurrentInputModel;
            if (input == null || subject == null) return null;
            var bodies = input.PileBodies ?? [];
            var grounds = input.GroundsInput ?? [];
            switch (target.Kind)
            {
                case PileDesign.Common.DiagnosticTargetKind.PileBody:
                    int b = bodies.IndexOf((PileBodyInput)subject);
                    return b < 0 ? null : target with { PileBodyNo = b + 1 };
                case PileDesign.Common.DiagnosticTargetKind.PileBodySegment:
                    for (int i = 0; i < bodies.Count; i++)
                    {
                        int s = bodies[i]?.PileBodySegments?.IndexOf((PileBodySegment)subject) ?? -1;
                        if (s >= 0) return target with { PileBodyNo = i + 1, SegmentNo = s + 1 };
                    }
                    return null;
                case PileDesign.Common.DiagnosticTargetKind.Ground:
                    int g = grounds.IndexOf((GroundInput)subject);
                    return g < 0 ? null : target with { GroundNo = g + 1 };
                case PileDesign.Common.DiagnosticTargetKind.GroundLayer:
                    for (int i = 0; i < grounds.Count; i++)
                    {
                        int l = grounds[i]?.GroundLayers?.IndexOf((GroundLayerInput)subject) ?? -1;
                        if (l >= 0) return target with { GroundNo = i + 1, LayerNo = l + 1 };
                    }
                    return null;
                default:
                    return null;
            }
        }

        /// <summary>番号がいまも頼んだときと同じ実体を指しているか (実体を控えていない場所は同じとみなす)。</summary>
        internal bool IsSameSubject(PileDesign.Common.DiagnosticTarget target, object? subjectAtRequest)
            => subjectAtRequest == null || ReferenceEquals(SubjectOf(target), subjectAtRequest);

        internal static string DescribeChangedSubject(PileDesign.Common.DiagnosticTarget target)
            => $"問題を見つけたあとに入力が変わり、「{target.Label}」が指すものが変わっています "
               + "(杭体・区間・地盤・土層を足した・消した・並べ替えたなど)。\n"
               + "違うものを直さないよう、入力画面は選ばずに開きます。直す対象を選び直してから、もう一度解析してください。";

        /// <summary>問題の場所の入力画面を開く。開く画面が無い場所なら false。<paramref name="focus"/> が false なら対象を選ばずに開く。</summary>
        internal bool OpenInputFor(PileDesign.Common.DiagnosticTarget target, bool focus = true)
        {
            // 無人実行 (試験など) では入力画面を開かない (モーダルの画面は閉じる人がいないと止まる)
            if (MessageService.IsUnattended) return false;
            InputFocus = focus ? target : null;
            try
            {
                switch (PileDesign.Services.DiagnosticSelection.DestinationOf(target))
                {
                    case PileDesign.Services.InputDestination.PileLayoutEdit:
                        // 一括変換は選んだ杭に効くので、その杭だけを選んでから開く (杭体・地盤は利用者が一覧から選び直す)
                        SelectForReview(PileDesign.Services.DiagnosticSelection.Resolve(
                            [PileDesign.Common.Diagnostic.Input(target, "")], CurrentInputModel));
                        EditAddPiles();
                        return true;
                    case PileDesign.Services.InputDestination.PileBodyWindow: OpenPileBodyWindow(); return true;
                    case PileDesign.Services.InputDestination.GroundWindow: OpenGroundWindow(); return true;
                    case PileDesign.Services.InputDestination.LoadCaseWindow: OpenLoadCaseWindow(); return true;
                    case PileDesign.Services.InputDestination.SettlementLayers:
                        if (ActivateGroupSettlementInputTabAction == null) return false;
                        ActivateGroupSettlementInputTabAction(GroupSettlementInputTab.SoilLayers);
                        return true;
                    default: return false;
                }
            }
            finally
            {
                InputFocus = null;
            }
        }

        // 杭体ウィンドウを開くメソッド
        [RelayCommand]
        public void OpenPileBodyWindow()
        {
            // ダイアログ前後で InputModel.PileBodies のインスタンス (コレクション参照) が変わったか判定する。
            // OnOk: 新しい PileBodies に差し替える → 変更ありと判定
            // OnCancel: 何もしない (参照据え置き) → 変更なしと判定
            // 変更がない場合は IsElementSplit を保持し、SoilPiles 再生成も省略する。
            var prevReference = CurrentInputModel?.PileBodies;

            OpenDialogWindowWithUndo<PileBodyViewModel, PileBodyWindow>(() =>
            {
                bool changed = !ReferenceEquals(CurrentInputModel?.PileBodies, prevReference);
                if (!changed) return;

                // 杭体変更後は杭要素分割を再生成（地層境界の節点追加が必要）
                IsElementSplit = false;
                RequestGenerateSoilPiles();
            }, undoDescription: "杭体 編集");
        }

        // 軸力チェック
        [RelayCommand]
        public void OnAxialForceCheck()
        {
            if (CurrentInputModel == null || CurrentInputModel.PileLayoutItems == null || CurrentInputModel.PileLayoutItems.Count == 0)
            {
                MessageService.Show(GuardMessages.NoPileLayout, "確認", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            bool hasWarning = false;
            string warningMessage = "以下の項目に問題があります:\n";

            foreach (var pileLayout in CurrentInputModel.PileLayoutItems)
            {
                var force = pileLayout.AxialForceVL;
                var pileNo = pileLayout.PileNo;

                var pileBody = CurrentInputModel.PileBodyAt(pileLayout.PileBodyNo);
                if (pileBody == null)
                {
                    // 参照の切れた杭は飛ばさずに知らせる (以前は範囲外で例外になった)
                    hasWarning = true;
                    warningMessage += $"杭 No.{pileLayout.No}: 杭体番号 {pileLayout.PileBodyNo} の杭体がないため、軸力を確認できません。\n";
                    continue;
                }
                for (int i = 0; i < pileBody.PileBodySegments.Count; i++)
                {
                    var pileSection = pileBody.PileBodySegments[i].PileSection;

                    // 使用限界軸力チェック
                    // N-M曲線を1回取得して内部プロパティを初期化（ServiceLimitNMax等が転送される）
                    _ = pileSection.FactoredServiceNM;
                    double nMax = pileSection.ServiceLimitNMax;
                    double nMin = pileSection.ServiceLimitNMin;
                    // ServiceLimitNMax/NMinが0の場合はFactoredServiceNMax/NMinにフォールバック
                    if (nMax == 0 && nMin == 0)
                    {
                        nMax = pileSection.FactoredServiceNMax;
                        nMin = pileSection.FactoredServiceNMin;
                    }

                    if (nMax < force)
                    {
                        hasWarning = true;
                        warningMessage += $"- 杭配置番号{pileNo} セグメント{i + 1} 荷重ケース:VL:\n {ConcreteModelOptions.MapLimitStateText("使用限界")}軸力適用範囲Max{nMax:N0}kN < {force:N0}kN\n";
                    }
                    if (force < nMin)
                    {
                        hasWarning = true;
                        warningMessage += $"- 杭配置番号{pileNo} セグメント{i + 1} 荷重ケース:VL:\n {force:N0}kN < {ConcreteModelOptions.MapLimitStateText("使用限界")}軸力適用範囲Min{nMin:N0}kN\n";
                    }
                }
            }

            if (hasWarning)
                MessageService.Show(warningMessage, "警告", MessageBoxButton.OK, MessageBoxImage.Information);
            else
                ShowToast("各杭配置の軸力は各断面の軸力適用範囲内です。");
        }

        // 杭要素分割ウィンドウの再入ガード
        // 以前は変更前の写しを await Task.Run で取っており、その間に F4・Ctrl+D の連打で次の呼出しが入ると
        // 1 本目の ShowDialog 終了後に 2 本目が開いた。写しは UI スレッドで取るようにしたが、
        // ShowDialog の入れ子のメッセージループから入り直されても 2 本目を開かないよう残す
        private bool _isElementDivisionWindowOpening;

        // 杭要素分割ウィンドウを開くメソッド (コマンド名は OpenElementDivisionWindowCommand)
        [RelayCommand]
        public void OpenElementDivisionWindow()
        {
            if (_isElementDivisionWindowOpening) return;
            _isElementDivisionWindowOpening = true;
            try
            {
                if (IsPreparedForAnalysis())
                {
                    // ここでは確認を出さない。開くだけなら入力は変わらず
                    // (編集はすべて複製に対して行い、保存で初めて書き戻す)、
                    // 分割の中身を見たいだけのときに結果の破棄を聞かれてしまう。
                    // 確認は ElementDivisionViewModel の「保存」で出す。

                    // 杭下端より下方に土層・土質点が存在するかチェック
                    var validationError = ValidatePileAndGroundDepth();
                    if (!string.IsNullOrEmpty(validationError))
                    {
                        MessageService.Show(validationError, "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }

                    // 変更前の写し (元に戻す用) をダイアログ表示前に、UI スレッドで取る。
                    // 写しを作れなければ、分割は行えるが履歴には積まない (欠けた写しを積まない)。
                    //
                    // 以前は Task.Run で裏で取っていた。その間もメイン画面は操作できるので、写しの途中で
                    // 入力を編集する・Ctrl+Z で入力が差し替わると、途中まで古く途中から新しい写し、または
                    // 差し替え前の入力の写しが「分割の前」として履歴に積まれ、元に戻すとその入力が復元された。
                    // 写しは最大の計算例 (杭 108 本・39 本) でも数 ms で、編集のたびに UI スレッドで取っている
                    // 写し (SaveUndoState) と同じ重さなので、ここも UI スレッドで取る (入力が途中で変わりえない)。
                    InputModel? undoCopy = CopyBeforeElementDivision(CurrentInputModel);
                    bool splitBefore = IsElementSplit;

                    // ウィンドウを即座に表示（重い初期化はContentRenderedイベントで実行）
                    var window = new ElementDivisionWindow(this);
                    window.ShowDialog();

                    // 保存せずに閉じたときは入力を触っていないので、
                    // 編集済みの印も Undo の記録も残さない。残すと「見ただけ」で
                    // 保存を促され、Undo 履歴にも空の 1 手が積まれる。
                    if (window.IsSaved)
                    {
                        MarkPossiblyEdited();

                        // 変更の前後を 1 手として積む。以前は変更前の写しだけを積んでいたので、
                        // Ctrl+Z の行き先が分割の前にならず (1 つ前の編集まで戻るか、戻らない)、Ctrl+Y でも分割後に戻れなかった
                        var afterCopy = undoCopy == null ? null : TryCopyForHistory(CurrentInputModel, "杭要素分割");
                        if (undoCopy != null && afterCopy != null)
                        {
                            _undoManager.SaveSnapshotEdit(RememberElementSplit(undoCopy, splitBefore),
                                RememberElementSplit(afterCopy), "杭要素分割");
                            RaiseUndoStateChanged();
                        }
                        else
                        {
                            ShowToast("入力の写しを作れなかったため、杭要素分割は元に戻す操作に記録していません", 1);
                        }
                    }

                    UpdateWindowImmediate();
                }
            }
            finally
            {
                _isElementDivisionWindowOpening = false;
            }
        }

        /// <summary>
        /// 杭要素分割の変更前の写し (元に戻す用)。作れなければ null (分割は行えるが履歴には積まない)。
        /// 呼び出し元の UI スレッドで、その場で取る (裏で取ると、写しの途中で入力が編集・差し替えされうる)。
        /// </summary>
        internal static InputModel? CopyBeforeElementDivision(InputModel? source)
        {
            if (source == null) return null;
            try { return source.CopyForHistory(); }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "杭要素分割: 変更前の入力の写しを作れませんでした");
                return null;
            }
        }

        /// <summary>
        /// 杭下端より下方に土層・土質点が存在するかを検証する
        /// </summary>
        /// <returns>エラーメッセージ（問題なければnull）</returns>
        private string? ValidatePileAndGroundDepth()
        {
            var errors = new System.Text.StringBuilder();

            foreach (var pileLayout in CurrentInputModel.PileLayoutItems)
            {
                int groundNo = pileLayout.GroundNo;
                int pileBodyNo = pileLayout.PileBodyNo;

                if (groundNo < 1 || groundNo > CurrentInputModel.GroundsInput.Count) continue;
                if (pileBodyNo < 1 || pileBodyNo > CurrentInputModel.PileBodies.Count) continue;

                var groundInput = CurrentInputModel.GroundAt(groundNo)!;
                var pileBody = CurrentInputModel.PileBodyAt(pileBodyNo)!;

                // 杭下端標高を計算 (v2 セマンティクス: pile.Z は接合節点 Z なので、杭頭は PileHeadZ)
                double pileTopAltitude = pileLayout.PileHeadZ;
                double pileLength = pileBody.PileBodySegments.Sum(seg => seg.SegmentLength);
                double pileBottomAltitude = pileTopAltitude - pileLength;

                // 土層の最下層標高をチェック
                if (groundInput.GroundLayers != null && groundInput.GroundLayers.Count > 0)
                {
                    double groundBottomAltitude = groundInput.GroundLayers.Min(layer => layer.BottomAltitude);
                    double groundTopAltitude = groundInput.GroundLayers.Max(layer => layer.BottomAltitude + layer.LayerThickness);

                    if (pileBottomAltitude < groundBottomAltitude)
                    {
                        errors.AppendLine($"杭配置No.{pileLayout.PileNo}: 杭下端Z({pileBottomAltitude:F2}m)が土層の最下層Z({groundBottomAltitude:F2}m)より下にあります。");
                    }
                    // 杭頭が地盤上端より上に浮いているケース（水平土ばねが効かなくなる）
                    if (pileTopAltitude > groundTopAltitude)
                    {
                        errors.AppendLine($"杭配置No.{pileLayout.PileNo}: 杭頭Z({pileTopAltitude:F2}m)が土層の最上層Z({groundTopAltitude:F2}m)より上にあります。");
                    }
                    // 完全に交差しない場合（杭が地盤の完全に上 or 下）
                    if (pileBottomAltitude >= groundTopAltitude || pileTopAltitude <= groundBottomAltitude)
                    {
                        errors.AppendLine($"杭配置No.{pileLayout.PileNo}: 杭 Z 範囲 [{pileBottomAltitude:F2}〜{pileTopAltitude:F2}] が地盤 Z 範囲 [{groundBottomAltitude:F2}〜{groundTopAltitude:F2}] と全く重なっていません。リボンの「プロジェクト 情報」で「Z=0 の標高」を確認してください。");
                    }
                }
                else
                {
                    errors.AppendLine($"杭配置No.{pileLayout.PileNo}: 地盤No.{groundNo}に土層データがありません。");
                }

                // 土質点の最深深度をチェック
                if (groundInput.GroundMassesData != null && groundInput.GroundMassesData.Count > 0)
                {
                    double massBottomAltitude = groundInput.GroundMassesData.Min(mass => mass.AltitudeDepth);
                    if (pileBottomAltitude < massBottomAltitude)
                    {
                        errors.AppendLine($"杭配置No.{pileLayout.PileNo}: 杭下端標高({pileBottomAltitude:F2}m)が土質点の最深標高({massBottomAltitude:F2}m)より下にあります。");
                    }
                }
                else
                {
                    errors.AppendLine($"杭配置No.{pileLayout.PileNo}: 地盤No.{groundNo}に土質点データがありません。");
                }
            }

            // 根入部の地盤カバーチェック
            var embedment = CurrentInputModel.EmbedmentInput;
            if (embedment?.EmbedmentLayers != null && embedment.EmbedmentLayers.Count > 0)
            {
                int embGroundNo = embedment.GroundNo;
                if (embGroundNo < 1 || embGroundNo > CurrentInputModel.GroundsInput.Count)
                {
                    errors.AppendLine($"根入部: 地盤番号{embGroundNo}が存在しません。");
                }
                else
                {
                    var embGround = CurrentInputModel.GroundAt(embGroundNo)!;
                    double embTop = embedment.EmbedmentLayers[0].TopAltitude;
                    double embBottom = embedment.EmbedmentLayers[^1].BottomAltitude;

                    if (embGround.GroundLayers != null && embGround.GroundLayers.Count > 0)
                    {
                        double groundTop = embGround.GroundLayers.Max(layer => layer.BottomAltitude + layer.LayerThickness);
                        double groundBottom = embGround.GroundLayers.Min(layer => layer.BottomAltitude);

                        if (embTop > groundTop)
                        {
                            errors.AppendLine($"根入部: 根入上端標高({embTop:F2}m)が地盤No.{embGroundNo}の最上層標高({groundTop:F2}m)より上にあります。");
                        }
                        if (embBottom < groundBottom)
                        {
                            errors.AppendLine($"根入部: 根入下端標高({embBottom:F2}m)が地盤No.{embGroundNo}の最下層標高({groundBottom:F2}m)より下にあります。");
                        }
                    }
                    else
                    {
                        errors.AppendLine($"根入部: 地盤No.{embGroundNo}に土層データがありません。");
                    }
                }
            }

            return errors.Length > 0 ? errors.ToString() : null;
        }

        /// <summary>
        /// 杭要素分割が済んでいることを確かめる。<b>済んでいなければ、その場で訊いて実行する。</b>
        ///
        /// <para>足りない前提が分かっていて、それを済ませる画面もこちらが持っているのに
        /// 「リボンの『杭要素分割』(F4) を実行してください」で終わらせていた。閉じて探して
        /// 実行して、もう一度呼ぶ——<b>四手かかっていたものが一手になる</b>。</para>
        ///
        /// <para><b>勝手にはやらない。</b>分割は設定を選ぶ画面（F4）を通す作業で、無人で
        /// 走らせる口が無い。だから「開くところまで連れていく」までにする——黙って
        /// モデルを組み替えられるのは、頼んでいないことをされたのと同じ。</para>
        /// </summary>
        /// <param name="what">何をしようとして止まったか。「水平解析」など。</param>
        /// <returns>済んでいる（か、いま済ませた）なら true。</returns>
        private bool EnsureElementSplit(string what)
        {
            if (IsElementSplit) return true;

            if (!MessageService.Confirm(GuardMessages.NotElementSplitAsk(what), what)) return false;

            OpenElementDivisionWindowCommand.Execute(null);

            // 開いた画面で取り消されたかもしれない。**通ったことにしない。**
            return IsElementSplit;
        }

        // 沈下ウィンドウを開くメソッド
        //
        // **無効にせず、押させて理由を出す。**以前は CanExecute で塞いでいたので、
        // リボンのボタンは押しても何も返らなかった（キーだけが理由を出していた）。
        // 前提はここで確かめ、済んでいなければその場で訊く。
        [RelayCommand]
        public void OpenSettlementWindow()
        {
            if (!IsPreparedForAnalysis()) return;

            if (CurrentInputModel.ElementDivision.SoilPiles == null || CurrentInputModel.ElementDivision.SoilPiles.Count == 0)
            {
                MessageService.Show(GuardMessages.NoPileLayout);
                return;
            }

            if (!EnsureElementSplit("単杭沈下解析")) return;

            OpenDialogWindow<SettlementViewModel, SettlementWindow>(this);
            OpenPendingInputNavigation();
        }

        // 水平荷重解析ウィンドウを開くメソッド
        //
        // **無効にせず、押させて理由を出す。**以前は CanExecute で塞いでいた。ボタンと
        // キーで条件が二重になるのを避けるためだったが、塞ぐと<b>ボタンは押しても何も
        // 返らない</b>——キーだけが窓側の細工（ExplainIfAnalysisKeyIsBlocked）で理由を
        // 出していて、押した人と叩いた人で応えが違っていた。
        //
        // 前提をここで確かめれば、どこから呼んでも同じ応えになる。しかも
        // <b>済ませるところまで連れていける</b>——塞いだままでは案内しかできない。
        [RelayCommand]
        // await するところが無いので async にしない。async を付けたままだと
        // CS1998 になり、クリーンビルド (WPF の一時プロジェクト) でだけ失敗する。
        // 戻り値は Task のままにして、コマンドは AsyncRelayCommand として作らせる。
        public Task OpenLateralLoadAnalysisWindowAsync()
        {
            if (IsPreparedForAnalysis())
            {
                if (CurrentInputModel.ElementDivision.SoilPiles == null || CurrentInputModel.ElementDivision.SoilPiles.Count == 0)
                {
                    MessageService.Show(GuardMessages.NoPileLayout);
                    return Task.CompletedTask;
                }
                else
                {
                    if (!EnsureElementSplit("水平解析"))
                    {
                        return Task.CompletedTask;
                    }
                    else
                    {
                        try
                        {
                            // 杭配置番号を確実に同期
                            UpdatePileLayoutNo();

                            // 引張定着筋なしの半剛接合 (キャプテン/F.T.Pile/キャプリング) で
                            // 入力軸力が引張となっている杭がある場合は警告ダイアログを表示
                            WarnTensionInputAxialForSemiRigidPiles();

                            var viewModel = new HorizontalCalculationViewModel(this);
                            var window = new HorizontalCalculationWindow { DataContext = viewModel };

                            if (viewModel is ICloseable closeableViewModel)
                            {
                                if (window.IsLoaded && window.IsVisible)
                                    window.Close();
                            }

                            // ウィンドウを即座に表示（FEMモデル作成はLoadedイベントでバックグラウンド実行）
                            window.ShowDialog();
                        }
                        catch (Exception ex)
                        {
                            Serilog.Log.Error(ex, "ダイアログの表示に失敗");
                            MessageService.Show(GuardMessages.WindowOpenFailed("ウィンドウ"), "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
                        }
                        finally
                        {
                            // 念のため砂時計を戻す
                            Mouse.OverrideCursor = null;
                        }

                        // 解析結果がある場合、最初の解析ケースを選択
                        SelectFirstAnalysisResult();

                        // 変更: 即時実行
                        UpdateWindowImmediate();

                        // 入力の検査で止めたときに頼まれた入力画面を開く
                        OpenPendingInputNavigation();

                    }
                }
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// 引張定着筋なしの杭頭半剛接合工法 (キャプテン/F.T.Pile/キャプリング) を採用する杭で、
        /// 入力軸力 (常時/L1/L2) が引張となっているケースがあればまとめて警告ダイアログを表示する。
        /// 該当する場合 M-θ の最大抵抗モーメント Mu = 0 となり、杭頭は事実上ピン接合扱いになるため、
        /// 解析を続行する前にユーザに気付かせる。
        /// </summary>
        private void WarnTensionInputAxialForSemiRigidPiles()
        {
            if (CurrentInputModel?.PileLayoutItems == null || CurrentInputModel.PileBodies == null) return;
            var warnings = new List<string>();
            foreach (var pile in CurrentInputModel.PileLayoutItems)
            {
                int idx = pile.PileBodyNo - 1;
                if (idx < 0 || idx >= CurrentInputModel.PileBodies.Count) continue;
                var pileBody = CurrentInputModel.PileBodies[idx];
                var typeName = ViewModels.HorizontalCalculationViewModel.GetSemiRigidWithoutTensionBarPileTopName(pileBody);
                if (typeName == null) continue;

                // 入力軸力 (kN) — 圧縮を正、引張を負とする符号規約
                var tensileCases = new List<string>();
                if (pile.AxialForceVL < 0)
                    tensileCases.Add($"常時 ({pile.AxialForceVL:N1}kN)");
                if (CurrentInputModel.IsAxialForceSeparated)
                {
                    // 地震時軸力の分離入力: 組合せのうち最小の軸力が引張なら挙げる (どの組合せかを添える)
                    foreach (int level in new[] { 1, 2 })
                        for (int no = 1; no <= (pile.AxialForceUpperOf(level)?.Count ?? 0); no++)
                        {
                            var e = Models.InputData.SeismicAxialForces.Envelope(CurrentInputModel, pile, no, level, reportFallback: false);
                            if (e.Min < 0)
                                tensileCases.Add($"L{level}-{no}{Models.InputData.SeismicAxialForces.CombinationSuffix(e.MinCombination)} ({e.Min:N1}kN)");
                        }
                }
                else if (pile.AxialForceLevel1s != null)
                {
                    for (int i = 0; i < pile.AxialForceLevel1s.Count; i++)
                        if (pile.AxialForceLevel1s[i] < 0)
                            tensileCases.Add($"L1-{i + 1} ({pile.AxialForceLevel1s[i]:N1}kN)");
                }
                if (!CurrentInputModel.IsAxialForceSeparated && pile.AxialForceLevel2s != null)
                {
                    for (int i = 0; i < pile.AxialForceLevel2s.Count; i++)
                        if (pile.AxialForceLevel2s[i] < 0)
                            tensileCases.Add($"L2-{i + 1} ({pile.AxialForceLevel2s[i]:N1}kN)");
                }
                if (tensileCases.Count > 0)
                {
                    warnings.Add($"  ・杭No.{pile.No} ({typeName}): {string.Join(", ", tensileCases)}");
                }
            }
            if (warnings.Count == 0) return;

            var msg =
                "以下の杭で『引張定着筋なし』の杭頭半剛接合工法を採用していますが、入力軸力が引張となっています。\n" +
                "この場合、解析中は当該杭の杭頭を「軸剛性 0、曲げ剛性 0」(Uz 並進 master-slave 解放 + Mu=0) " +
                "として扱います (詳細はヘルプ「引張軸力時の杭頭軸剛性解放」参照)。\n\n" +
                string.Join("\n", warnings) +
                "\n\n対応案:\n" +
                "  ① 引張定着筋を設置する\n" +
                "  ② 入力軸力を見直す\n" +
                "  ③ 杭頭工法を変更する";
            PileDesign.Services.MessageService.Show(
                msg, "杭頭半剛接合 軸力チェック",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Warning);
        }

        /// <summary>
        /// 解析結果の最初のケースの荷重ケース・荷重組合せ・液状化状態を選択する
        /// </summary>
        private void SelectFirstAnalysisResult()
        {
            var firstResult = CurrentModel?.AnalysisStepResults?.FirstOrDefault();
            if (firstResult == null) return;

            // 荷重ケースを選択
            if (firstResult.LoadCase != null)
            {
                SelectedLoadCaseName = firstResult.LoadCase.LoadName;
            }

            // 荷重組合せを選択
            if (firstResult.LoadCombination != null)
            {
                SelectedLoadCombinationName = LoadCombinations.LabelOf(
                    CurrentInputModel?.LoadCasesInput?.LoadCombinations, firstResult.LoadCombination);
            }

            // 液状化状態を選択
            IsLiquefaction = firstResult.IsLiquefaction;
        }

        /// <summary>
        /// 基礎梁考慮沈下解析ボタンの活性条件:
        ///   - 杭が 1 本以上配置されている
        ///   - 基礎梁が 1 件以上定義されている
        ///   - 単杭沈下解析が完了している (各杭の LoadDisplacements が計算済み)
        /// いずれか満たさない間 UI 上はボタン灰色化 (D.13 の一環)。
        /// </summary>
        public bool CanOpenVerticalBeamCalculation()
        {
            if (CurrentInputModel?.PileLayoutItems is not { Count: > 0 }) return false;
            if (CurrentInputModel.FoundationBeamInput?.Beams is not { Count: > 0 }) return false;

            var soilPiles = CurrentInputModel.ElementDivision?.SoilPiles;
            if (soilPiles == null || soilPiles.Count == 0) return false;
            foreach (var sp in soilPiles)
            {
                if (sp.LoadDisplacements == null || sp.LoadDisplacements.Count == 0) return false;
            }
            return true;
        }

        /// <summary>
        /// 基礎梁考慮の沈下が開けない理由。開けるなら null。
        ///
        /// <para><b>前提が一つではない。</b>杭・基礎梁・単杭沈下の荷重-変位——どれが
        /// 足りないかで直し方が違う。以前は一律に「杭要素分割が済んでいません」と出して
        /// いたが、分割は済んでいるので、言われたとおり F4 をやり直しても直らない。</para>
        /// </summary>
        public string? DescribeVerticalBeamBlocker()
        {
            if (CurrentInputModel?.PileLayoutItems is not { Count: > 0 }) return GuardMessages.NoPileLayout;
            if (CurrentInputModel.FoundationBeamInput?.Beams is not { Count: > 0 }) return GuardMessages.NoFoundationBeam;

            var soilPiles = CurrentInputModel.ElementDivision?.SoilPiles;
            if (soilPiles == null || soilPiles.Count == 0) return GuardMessages.NotElementSplit;

            foreach (var sp in soilPiles)
            {
                if (sp.LoadDisplacements == null || sp.LoadDisplacements.Count == 0)
                    return GuardMessages.NoLoadDisplacements;
            }

            return null;
        }

        // 基礎梁鉛直解析ウィンドウを開くメソッド
        [RelayCommand(CanExecute = nameof(CanOpenVerticalBeamCalculation))]
        public void OpenVerticalBeamCalculation()
        {
            // バリデーション
            if (CurrentInputModel.PileLayoutItems == null || CurrentInputModel.PileLayoutItems.Count == 0)
            {
                MessageService.Show(GuardMessages.NoPileLayout, "入力エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (CurrentInputModel.FoundationBeamInput?.Beams == null || CurrentInputModel.FoundationBeamInput.Beams.Count == 0)
            {
                MessageService.Show(GuardMessages.NoFoundationBeam, "入力エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // LoadDisplacementsが計算済みか確認（ElementDivision.SoilPilesから直接チェック）
            bool anyMissing = false;
            var soilPiles = CurrentInputModel.ElementDivision?.SoilPiles;
            if (soilPiles == null || soilPiles.Count == 0)
            {
                anyMissing = true;
            }
            else
            {
                foreach (var sp in soilPiles)
                {
                    if (sp.LoadDisplacements == null || sp.LoadDisplacements.Count == 0)
                    {
                        anyMissing = true;
                        break;
                    }
                }
            }
            // 杭頭ばねは単杭沈下の荷重-沈下曲線から作る。曲線が入力の変更より前のものなら、使うか尋ねる
            if (!anyMissing && !ConfirmUsingStaleSettlementResults("単杭沈下解析（基礎梁考慮）", "杭頭ばね", SettlementAnalyses.SinglePile))
                return;
            if (anyMissing)
            {
                MessageService.Show("単杭沈下解析が未実行の杭があります。\n\n" +
                    "単杭沈下解析（基礎梁考慮）には、各杭の荷重-沈下関係（単杭沈下解析の結果）が必要です。\n" +
                    "先に「単杭沈下解析」を実行してください。\n\n" +
                    "※群杭沈下解析とは別の解析です。",
                    "入力エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                // 杭配置番号を確実に同期
                UpdatePileLayoutNo();

                var viewModel = new VerticalBeamCalculationViewModel(this);
                var window = new Views.VerticalBeamCalculationWindow { DataContext = viewModel };
                window.Owner = Application.Current.MainWindow;
                window.ShowDialog();

                // 解析結果をメイン画面に転送（保存して閉じた場合のみ）
                if (viewModel.IsSaved && viewModel.CaseResults.Count > 0)
                {
                    VerticalBeamCaseResults = new ObservableCollection<FEM.VerticalBeamCaseResult>(viewModel.CaseResults);
                    IsVerticalBeamAnalysisDone = true;
                    // 受け取った結果だけを「最新」とする (保存せずに閉じたときは、前の結果の印を変えない)。
                    // 印を降ろすのはこの解析の分だけ。以前は沈下系の 4 つの解析の印をまとめて降ろしていた
                    MarkSettlementResultsCurrent(SettlementAnalyses.VerticalBeam);
                    CaptureAnalysisResultSet(viewModel.LastRunSettings);

                    // 計算ログを別途保存
                    SetVerticalBeamAnalysisLogs(viewModel.CalculationLog);
                    RaiseResultCommandsCanExecute();

                    UpdateWindowImmediate();
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "ダイアログの表示に失敗");
                            MessageService.Show(GuardMessages.WindowOpenFailed("ウィンドウ"), "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            OpenPendingInputNavigation();
        }

        // 解析準備ができているかを確認するメソッド
        private bool IsPreparedForAnalysis()
        {
            if (CurrentInputModel.PileLayoutItems.Count == 0)
            {
                PileDesign.Services.MessageService.Show(GuardMessages.NoPileLayout);
                return false;
            }
            return true;
        }

        [RelayCommand]
        private void UpdateView()
        {
            UpdateCanvas3DAction?.Invoke();
        }

        [RelayCommand]
        private void GroundInputCopyToSettlementGroundLayers()
        {
            if (SelectedGroundInputModelNo < 1 || SelectedGroundInputModelNo > (CurrentInputModel.GroundsInput?.Count ?? 0))
            {
                MessageService.Show("地盤データが存在しません。");
                return;
            }

            // 沈下用の土層は群杭沈下だけが読む。水平解析の結果は陳腐化しない

            var groundInput = CurrentInputModel.GroundAt(SelectedGroundInputModelNo)!;
            double loadingPlaneAltitude = CurrentInputModel.PileGroupSettlement.LoadingPlaneAltitude;
            if (groundInput.GroundLayers == null || groundInput.GroundLayers.Any(layer => !double.IsFinite(layer.BottomAltitude)))
            { MessageService.Show("地盤の層境界に有限の標高が必要です。土層は変更しません。"); return; }

            // バッチ構築（1件ずつAddするとCollectionChanged連発で遅い）
            var list = new List<SettlementSoilLayer>();
            foreach (var layer in groundInput.GroundLayers)
            {
                if (layer.BottomAltitude < loadingPlaneAltitude)
                {
                    list.Add(new SettlementSoilLayer
                    {
                        BottomAltitude = layer.BottomAltitude,
                        Ek = layer.Es0,                  // 初期変形係数 Es0 = 2(1+νs)×Gs0
                        PoissonsRatio = layer.PoissonsRatio,
                        Thickness = 0,
                        Note = BuildSoilLayerNote(layer),
                        GranularityClass = layer.GranularityClass ?? ""  // 土層分類を引き継ぐ
                    });
                }
            }

            // 層厚を計算
            for (int i = 0; i < list.Count; i++)
            {
                list[i].Thickness = i == 0
                    ? loadingPlaneAltitude - list[i].BottomAltitude
                    : list[i - 1].BottomAltitude - list[i].BottomAltitude;
            }

            if (!double.IsFinite(loadingPlaneAltitude) || list.Any(layer =>
                !double.IsFinite(layer.BottomAltitude) || !double.IsFinite(layer.Thickness) || layer.Thickness <= 0 ||
                !double.IsFinite(layer.Ek) || layer.Ek <= 0 || !double.IsFinite(layer.PoissonsRatio)))
            { MessageService.Show("コピーする土層の層厚・変形係数・ポアソン比を確認してください。土層は変更しません。"); return; }
            var existing = CurrentInputModel.PileGroupSettlement.SettlementSoilLayers;
            if (existing != null && existing.Count == list.Count && existing.Zip(list).All(pair =>
                pair.First.BottomAltitude == pair.Second.BottomAltitude && pair.First.Thickness == pair.Second.Thickness &&
                pair.First.Ek == pair.Second.Ek && pair.First.PoissonsRatio == pair.Second.PoissonsRatio &&
                pair.First.Note == pair.Second.Note && pair.First.GranularityClass == pair.Second.GranularityClass)) return;
            var before = CaptureInputEdit();
            // 一括代入（CollectionChanged は1回だけ）
            CurrentInputModel.PileGroupSettlement.SettlementSoilLayers =
                new ObservableCollection<SettlementSoilLayer>(list);

            // 変更: 即時実行
            CompleteInputEdit(before, scope: AnalysisInputScope.Settlement);
        }

        // 備考文字列: 元地盤層の Es0 と νs を記載
        private static string BuildSoilLayerNote(GroundLayerInput layer)
        {
            var parts = new List<string>(2);
            if (layer.Es0 > 0) parts.Add($"Es0={layer.Es0:N0} kN/m²");
            if (layer.PoissonsRatio > 0) parts.Add($"νs={layer.PoissonsRatio:N2}");
            return string.Join(" / ", parts);
        }

        // AutoOverturningMomentCommand - 転倒モーメント自動計算
        [RelayCommand]
        private void AutoOverturningMoment()
        {
            // Undoポイントを追加

            var window = new AutoOverturningMomentWindow(this);

            var appMain = Application.Current?.MainWindow;
            if (appMain != null && appMain != window)
            {
                try { window.Owner = appMain; }
                catch (InvalidOperationException) { }
            }

            window.ShowDialog();

            UpdateSumAndOTM();
            // 変更: 即時実行
            UpdateWindowImmediate();
        }

        // AutoActionPointXYCommand - 作用点XY自動設定
        [RelayCommand]
        private void AutoActionPointXY()
        {
            // 作用点を杭配置の重心に移動
            OnMoveForceActionPointToAverageCenter();
        }

        /// <summary>
        /// 地震時軸力の入力/表示モード: false = 絶対 (VL + 変動 を直接編集)、true = 変動 (= 絶対 − VL)。
        /// ファイル別に永続化 (InputModel.IsAxialForceVariationMode) し、PileLayoutDataItem の setter は
        /// 静的フラグ AxialForceModeContext.IsVariationMode を参照する (両者を同時に更新)。
        ///
        /// 切替時のデータ変化: なし (絶対値は不変、変動値は派生値として表示するだけ)。
        /// 切替後の編集動作:
        ///   - 絶対モード: 絶対値を直接編集、VL 変更時は変動が再計算される (絶対は不変)
        ///   - 変動モード: 変動値を編集すると絶対値が自動更新、VL 変更時は絶対値が Δ VL シフト (変動は不変)
        ///
        /// 分離入力でも「絶対」を選べる。ただし組合せごとに値が変わるので、出すのは βU = βL = 1 の和
        /// (VL + ΔL(L) + ΔL(U)) で、<b>読み取り専用</b>——編集は変動の欄 (ΔL(U)・ΔL(L)) で行う
        /// (<see cref="IsAxialForceAbsoluteReadOnly"/>)。
        /// </summary>
        public bool IsAxialForceVariationMode
        {
            get => CurrentInputModel?.IsAxialForceVariationMode ?? false;
            set
            {
                if (CurrentInputModel == null) return;
                if (CurrentInputModel.IsAxialForceVariationMode == value) return;
                var before = CaptureInputEdit();
                CurrentInputModel.IsAxialForceVariationMode = value;
                Common.AxialForceModeContext.IsVariationMode = value;
                RaiseAxialForceModeChanged();
                // プロパティパネルの軸力ラベル/値表記が絶対⇔変動で切り替わるため再構築
                UpdatePropertyPanel();
                CompleteInputEdit(before, scope: AnalysisInputScope.None);
            }
        }

        /// <summary>
        /// 地震時軸力の分離入力 (InputModel.IsAxialForceSeparated)。オンのとき、地震時軸力を荷重組合せごとに
        /// N = VL + βL·ΔL(L) + βU·ΔL(U) で求め、「変動」では表が ΔL(U)・ΔL(L) の欄になる。
        /// 「絶対」も選べるが、そこに出すのは βU = βL = 1 の和で読み取り専用
        /// (<see cref="IsAxialForceSeparatedSumColumnsVisible"/>)。
        /// 解析・検定・沈下の結果を変えるので、切り替えは軸力の表の編集と同じく、確認のうえ結果を消してから行う。
        /// 分離しない入力 (AxialForceLevel1s/2s) と分離入力の値は別に持つが、入力済みの軸力は
        /// 切り替えのときに引き継ぐ (<see cref="AskAxialForceTakeOver"/>)。
        /// </summary>
        public bool IsAxialForceSeparated
        {
            get => CurrentInputModel?.IsAxialForceSeparated ?? false;
            set
            {
                if (CurrentInputModel == null || CurrentInputModel.IsAxialForceSeparated == value) return;

                // **引き継ぎを先に訊く。**ここでやめる人が居るので、結果を消す前に訊く
                // ——順を逆にすると、やめたのに解析結果だけ消えて戻ってこない。
                if (!AskAxialForceTakeOver(value, out var takeOver))
                {
                    OnPropertyChanged();   // チェックボックスを元に戻す
                    return;
                }

                const string description = "地震時軸力の分離入力の切り替え";
                if (!ConfirmAnalysisConditionChange("反復", description) || !CheckAndResetAnalysisResultsKeepingSplit(description))
                {
                    OnPropertyChanged();   // チェックボックスを元に戻す
                    return;
                }
                var before = CaptureInputEdit();
                CurrentInputModel.IsAxialForceSeparated = value;

                // 引き継ぎは控えを採ったあと。**切り替えと同じ一手で元に戻る。**
                takeOver?.Invoke();

                if (value && !CurrentInputModel.IsAxialForceVariationMode)
                {
                    CurrentInputModel.IsAxialForceVariationMode = true;
                    Common.AxialForceModeContext.IsVariationMode = true;
                }
                RaiseAxialForceModeChanged();
                UpdatePropertyPanel();
                UpdateSumAndOTM();
                if (CurrentInputModel.LoadCasesInput?.AllSeismicLoadCases is { } cases)
                    foreach (var lc in cases) lc?.RaiseForceSummaryChanged();
                CompleteInputEdit(before, description);
            }
        }

        /// <summary>
        /// ΔL(U) の割合 (%) を聞く。画面側 (<c>MainWindow</c>) が入れる。初期値を渡し、入力された文字を返す
        /// (キャンセルなら null)。入っていなければ比例配分は選べない。
        /// </summary>
        public Func<string, string?>? AskUpperSharePercent { get; set; }

        /// <summary>比例配分の割合の初期値 (%)。変動軸力は骨組解析の値、つまり上部構造の分で入れることが多い。</summary>
        internal const double DefaultUpperSharePercent = 100.0;

        /// <summary>
        /// 分離入力を切り替えるとき、<b>入力済みの軸力をどう引き継ぐか</b>を訊く。
        ///
        /// <para>分けない入力 (絶対値) と分離入力 (ΔL(U)・ΔL(L)) は別に持っているので、切り替えただけでは
        /// 引き継がれない。入力済みの軸力が 0 に見えるので、入れ直すかチェックを戻すしかなかった。</para>
        ///
        /// <para>オンにするとき: 変動軸力 ΔL を比例配分するか、ΔL(U)・ΔL(L) を 0 にするかを訊く。
        /// 比例配分なら ΔL(U) の割合 (0〜100%) も訊く。オフにするとき: 変動軸力 ΔL を ΔL(L) + ΔL(U) に
        /// することを伝える。<b>入っていなければ訊かない</b>——新しいファイルで毎回出るのは邪魔なだけ。</para>
        ///
        /// <para><b>訊かないときも、切り替え先には 0 を書く。</b>以前は訊かないときに切り替え先を書き換えず、
        /// 前に使っていた値 (分離入力の ΔL(U) = 100 kN など) がそのまま現れて、計算に使う軸力が
        /// 切り替える直前の入力と違っていた (2026-11-04 外部レビュー)。訊くかどうかと引き継ぐかどうかは別。</para>
        /// </summary>
        /// <param name="toSeparated">これから分離入力にするか (false なら、やめる)。</param>
        /// <param name="takeOver">引き継ぎの処理。引き継がないときは null。</param>
        /// <returns>続けてよいか (キャンセルなら false)。</returns>
        private bool AskAxialForceTakeOver(bool toSeparated, out Action? takeOver)
        {
            takeOver = null;
            var piles = CurrentInputModel?.PileLayoutItems;
            if (piles == null) return true;

            if (toSeparated)
            {
                // 変動が無ければ訊かずに、ΔL(U)・ΔL(L) を 0 にする (前に分離入力で使っていた値を残さない)
                if (!AxialForceSeparation.HasVariation(piles))
                {
                    takeOver = () => AxialForceSeparation.Clear(piles);
                    return true;
                }

                var answer = MessageService.ConfirmWithCancel(
                    GuardMessages.SeparateAxialForceTakeOver, "地震時軸力の分離入力");

                if (answer == MessageBoxResult.Cancel) return false;

                if (answer == MessageBoxResult.No)
                {
                    takeOver = () => AxialForceSeparation.Clear(piles);
                    return true;
                }

                if (AskUpperShare() is not { } share) return false;

                takeOver = () => AxialForceSeparation.Split(piles, share);
                return true;
            }

            // ΔL(U)・ΔL(L) がすべて 0 なら訊かずに、変動軸力を 0 (絶対値 = VL) にする (分けない入力の古い値を残さない)
            if (!AxialForceSeparation.HasSeparated(piles))
            {
                takeOver = () => AxialForceSeparation.Merge(piles);
                return true;
            }

            if (MessageService.Show(
                    GuardMessages.MergeAxialForceTakeOver, "地震時軸力の分離入力",
                    MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
            {
                return false;
            }

            takeOver = () => AxialForceSeparation.Merge(piles);
            return true;
        }

        /// <summary>
        /// ΔL(U) の割合を聞いて 0.0〜1.0 で返す。キャンセル・読めない値なら null。
        ///
        /// <para><b>聞き直しは 3 回まで。</b>無人実行や試験で同じ答えが返り続けると、
        /// 聞き直しの繰り返しから出られなくなる。</para>
        /// </summary>
        private double? AskUpperShare()
        {
            if (AskUpperSharePercent == null) return null;

            string initial = DefaultUpperSharePercent.ToString("0.#", CultureInfo.InvariantCulture);

            for (int attempt = 0; attempt < 3; attempt++)
            {
                string? answer = AskUpperSharePercent(initial);
                if (answer == null) return null;   // キャンセル

                if (double.TryParse(answer.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double percent)
                    && percent >= 0.0 && percent <= 100.0)
                {
                    return percent / 100.0;
                }

                MessageService.ShowWarning(GuardMessages.UpperShareRejected, "入力の確認");
                initial = answer;
            }

            return null;
        }

        /// <summary>軸力の表の「絶対」の打てる欄を出すか (分離入力でなく、絶対モード)。</summary>
        public bool IsAxialForceAbsoluteColumnsVisible => !IsAxialForceSeparated && !IsAxialForceVariationMode;

        /// <summary>軸力の表の「変動 (ΔL1-1 など)」の欄を出すか (分離入力でなく、変動モード)。</summary>
        public bool IsAxialForceVariationColumnsVisible => !IsAxialForceSeparated && IsAxialForceVariationMode;

        /// <summary>
        /// 軸力の表の<b>分離入力の絶対軸力</b>の欄を出すか (分離入力の絶対モード)。
        ///
        /// <para>出すのは βU = βL = 1 の和 (VL + ΔL(L) + ΔL(U)) で、<b>読み取り専用</b>。
        /// 組合せごとに値が変わるので、打った値をどの組合せの ΔL(U)・ΔL(L) へ戻すかが決まらない
        /// ——編集は変動の欄で行う。</para>
        /// </summary>
        public bool IsAxialForceSeparatedSumColumnsVisible => IsAxialForceSeparated && !IsAxialForceVariationMode;

        /// <summary>
        /// 分離入力の絶対モードであることの断り書きを出すか。
        /// <b>何の和を見ているのかが分からないと、組合せの係数を掛けた値だと読まれる。</b>
        /// </summary>
        public bool IsSeparatedAbsoluteNoticeVisible => IsAxialForceSeparatedSumColumnsVisible;

        /// <summary>軸力モードの切り替え・分離入力の切り替えに関わる表示をまとめて通知する。</summary>
        internal void RaiseAxialForceModeChanged()
        {
            OnPropertyChanged(nameof(IsAxialForceVariationMode));
            OnPropertyChanged(nameof(IsAxialForceSeparated));
            OnPropertyChanged(nameof(IsAxialForceAbsoluteColumnsVisible));
            OnPropertyChanged(nameof(IsAxialForceVariationColumnsVisible));
            OnPropertyChanged(nameof(IsAxialForceSeparatedSumColumnsVisible));
            OnPropertyChanged(nameof(IsSeparatedAbsoluteNoticeVisible));
        }

        /// <summary>
        /// 全杭の L1/L2 軸力 (AxialForceLevel1s / AxialForceLevel2s) に各杭の VL (VL0 + VLadd) を加算する。
        /// 入力データが「地震時 ΔN」(増分) の場合に「VL + 地震時」(全軸力) へ変換するためのユーティリティ。
        /// </summary>
        // 地震時軸力への VL の加算・減算は、杭配置編集ウィンドウの「追加」で行う (旧 AddVLToL1L2AxialForce /
        // SubtractVLFromL1L2AxialForce はどこからも辿れなかったので 2026-09-19 に撤去)。

        /// <summary>
        /// 全杭の L1/L2 軸力 (AxialForceLevel1s / AxialForceLevel2s) から各杭の VL (VL0 + VLadd) を減算する。
        /// 「VL を加算」を誤適用した場合の取り消しや、「VL + 地震時」を「地震時 ΔN」へ戻す変換に使用。
        /// </summary>
        // (上の注記を参照)

        /// <summary>
        /// 選択された杭を削除するコマンド
        /// </summary>
        [RelayCommand]
        private void DeletePiles()
            => DeleteInputItems(CurrentInputModel.PileLayoutItems.Where(x => x.IsSelected).ToList(), null, null, "杭配置 削除");

        /// <summary>
        /// 杭・一般節点・梁要素を削除する (杭配置表の行の削除ボタン・Delete キー・削除コマンドの共通の入口)。
        /// 消える杭・節点につながる梁要素も消し、残る杭を指す番号 (一般節点・矩形荷重の対応杭) を付け直す。
        /// 杭を消すときは杭要素分割を取り消す (確認を出す)。削除の前後を 1 手として履歴に積み、再解析が必要の印を付ける。
        ///
        /// 以前は入口ごとに別の書き方で、行の削除ボタンと Delete キーは削除前の状態しか積まず (Ctrl+Y で戻らない)、
        /// 番号の付け直しも杭要素分割の取り消しもしていなかった。消した杭より後ろの杭に対応付けた矩形荷重・一般節点が
        /// 1 つ後ろの別の杭を指し、分割済みのまま古い土層-杭セットで解いていた。行の削除ボタンは、つながった梁要素も消していなかった。
        /// </summary>
        /// <returns>削除したら true (対象が無い・確認で断ったら false)。</returns>
        internal bool DeleteInputItems(IReadOnlyCollection<PileLayoutDataItem>? piles, IReadOnlyCollection<InputNode>? nodes,
            IReadOnlyCollection<FoundationBeam>? beams, string description)
        {
            var input = CurrentInputModel;
            if (input == null) return false;
            var pilesToRemove = (piles ?? []).Where(p => p != null && input.PileLayoutItems.Contains(p)).Distinct().ToList();
            var nodesToRemove = (nodes ?? []).Where(n => n != null && (input.InputNodes?.Contains(n) ?? false)).Distinct().ToList();
            var beamsToRemove = (beams ?? []).Where(b => b != null && (input.FoundationBeamInput?.Beams?.Contains(b) ?? false)).Distinct().ToList();

            // 消える杭・節点につながる梁要素も消す (端点の無い梁を残さない)
            var pileIds = new HashSet<Guid>(pilesToRemove.Select(p => p.UniqueId));
            var nodeIds = new HashSet<Guid>(nodesToRemove.Select(n => n.UniqueId));
            foreach (var beam in input.FoundationBeamInput?.Beams ?? [])
            {
                if (beamsToRemove.Contains(beam)) continue;
                bool connected =
                    (beam.NodeI_Type == NodeReferenceType.PileLayout && pileIds.Contains(beam.NodeI_Id)) ||
                    (beam.NodeJ_Type == NodeReferenceType.PileLayout && pileIds.Contains(beam.NodeJ_Id)) ||
                    (beam.NodeI_Type == NodeReferenceType.GeneralNode && nodeIds.Contains(beam.NodeI_Id)) ||
                    (beam.NodeJ_Type == NodeReferenceType.GeneralNode && nodeIds.Contains(beam.NodeJ_Id));
                if (connected) beamsToRemove.Add(beam);
            }
            if (pilesToRemove.Count == 0 && nodesToRemove.Count == 0 && beamsToRemove.Count == 0) return false;

            // 杭が変われば土層-杭セットが変わるので、杭要素分割は成り立たない
            if (!ConfirmDiscardInvalidatedByInputChange(pilesToRemove.Count > 0)) return false;
            var oldNumbers = input.PileLayoutItems.ToDictionary(p => p.UniqueId, p => (p.No, p.PileNo));

            var before = CaptureInputEdit();
            foreach (var beam in beamsToRemove) input.FoundationBeamInput!.Beams.Remove(beam);
            foreach (var node in nodesToRemove) input.InputNodes!.Remove(node);
            foreach (var pile in pilesToRemove) input.PileLayoutItems.Remove(pile);
            if (pilesToRemove.Count > 0)
            {
                RemapRemainingPileLinks(oldNumbers);
                UpdatePileLayoutNo();
            }
            CompleteInputEdit(before, description);
            return true;
        }

        /// <summary>
        /// すべての杭の選択を解除するコマンド
        /// </summary>
        [RelayCommand]
        private void DeselectPiles()
        {
            foreach (var item in CurrentInputModel.PileLayoutItems)
                item.IsSelected = false;

            RequestUpdateWindow();
        }

        /// <summary>
        /// 選択された梁要素 (FoundationBeamInput.Beams) を削除するコマンド。
        /// 削除対象の端点ノードは残す (他梁が参照している可能性があるため、孤立ノードはユーザーが手動整理)。
        /// </summary>
        [RelayCommand]
        private void DeleteBeams()
        {

            var beams = CurrentInputModel?.FoundationBeamInput?.Beams;
            if (beams == null) return;
            var toRemove = beams.Where(b => b.IsSelected).ToList();
            if (toRemove.Count == 0) return;
            if (!ConfirmDiscardInvalidatedByInputChange(true)) return;

            var before = CaptureInputEdit();
            foreach (var beam in toRemove)
                beams.Remove(beam);

            // 旧 No プロパティ廃止: 番号 = 位置インデックスで自動的に追従

            CompleteInputEdit(before);
        }

        /// <summary>
        /// すべての梁要素の選択を解除するコマンド。
        /// </summary>
        [RelayCommand]
        private void DeselectBeams()
        {
            var beams = CurrentInputModel?.FoundationBeamInput?.Beams;
            if (beams == null) return;
            foreach (var beam in beams)
                beam.IsSelected = false;

            RequestUpdateWindow();
        }

        /// <summary>
        /// 選択された杭接合節点⇔一般節点を相互変換するコマンド
        /// </summary>
        [RelayCommand]
        private void ConvertNodeType()
        {

            var selectedPiles = CurrentInputModel.PileLayoutItems.Where(p => p.IsSelected).ToList();
            var selectedNodes = CurrentInputModel.InputNodes?
                .Where(n => n.IsSelected && n.Type == NodeType.General).ToList()
                ?? [];

            if (selectedPiles.Count == 0 && selectedNodes.Count == 0) return;

            if (!ConfirmDiscardInvalidatedByInputChange(true)) return;
            var before = CaptureInputEdit();
            var oldNumbers = CurrentInputModel.PileLayoutItems.ToDictionary(p => p.UniqueId, p => (p.No, p.PileNo));
            var replacements = new Dictionary<(NodeReferenceType Type, Guid Id), (NodeReferenceType Type, Guid Id)>();
            var deltaZc = GetMostCommonDeltaZc();

            // 杭接合節点 → 一般節点: 接合節点位置 (= pile.Z) に一般節点を配置 (v2 セマンティクス)
            foreach (var pile in selectedPiles)
            {
                var newNode = new InputNode
                {
                    No = CurrentInputModel.InputNodes.Count + 1,
                    Type = NodeType.General,
                    X = pile.X,
                    Y = pile.Y,
                    Z = pile.Z,
                };

                replacements[(NodeReferenceType.PileLayout, pile.UniqueId)] = (NodeReferenceType.GeneralNode, newNode.UniqueId);
                CurrentInputModel.PileLayoutItems.Remove(pile);
                CurrentInputModel.InputNodes.Add(newNode);
            }

            // 一般節点 → 杭接合節点: 一般節点 (X,Y,Z) をそのまま接合節点とする (v2 セマンティクス)
            // ΔZc は既存杭配置の最頻値を使用（杭配置がない場合はデフォルト 1.0）
            foreach (var node in selectedNodes)
            {
                var newPile = new PileLayoutDataItem
                {
                    X = node.X,
                    Y = node.Y,
                    Z = node.Z,
                    PileBodyNo = 1,
                    GroundNo = 1,
                    FoundationBeamDeltaZc = deltaZc,
                };
                newPile.SetMainWindowViewModel(this);

                replacements[(NodeReferenceType.GeneralNode, node.UniqueId)] = (NodeReferenceType.PileLayout, newPile.UniqueId);
                CurrentInputModel.InputNodes.Remove(node);
                CurrentInputModel.PileLayoutItems.Add(newPile);
            }

            foreach (var beam in CurrentInputModel.FoundationBeamInput?.Beams ?? [])
            {
                if (replacements.TryGetValue((beam.NodeI_Type, beam.NodeI_Id), out var i)) (beam.NodeI_Type, beam.NodeI_Id) = i;
                if (replacements.TryGetValue((beam.NodeJ_Type, beam.NodeJ_Id), out var j)) (beam.NodeJ_Type, beam.NodeJ_Id) = j;
            }
            RemapRemainingPileLinks(oldNumbers);
            UpdatePileLayoutNo();
            for (int i = 0; i < CurrentInputModel.InputNodes.Count; i++) CurrentInputModel.InputNodes[i].No = i + 1;
            if (selectedNodes.Count > 0) RequestGenerateSoilPiles();
            CompleteInputEdit(before);
        }

        /// <summary>
        /// 既存の杭配置でもっとも多いΔZcを返す（杭配置がない場合はデフォルト 1.0）
        /// </summary>
        private double GetMostCommonDeltaZc()
        {
            var piles = CurrentInputModel.PileLayoutItems;
            if (piles == null || piles.Count == 0) return 1.0;

            return piles
                .GroupBy(p => p.FoundationBeamDeltaZc)
                .OrderByDescending(g => g.Count())
                .First()
                .Key;
        }


        /// <summary>
        /// アプリの致命的例外時に呼び出される緊急 AutoSave。成功時はファイルパス、
        /// 失敗時 (または初期化前) は null を返す。例外を投げない。
        /// </summary>
        public string? TryEmergencyAutoSave()
        {
            try { return _autoSaveService?.TryEmergencyAutoSave(); }
            catch { return null; }
        }

        /// <summary>
        /// メイン画面が閉じたときに呼ぶ。このセッションの定期の自動保存を確認済みにし、
        /// 次の起動で復元を勧めないようにする (<see cref="AutoSaveService.EndSessionNormally"/>)。
        /// </summary>
        public void EndAutoSaveSessionNormally()
        {
            try { _autoSaveService?.EndSessionNormally(); }
            catch (Exception ex) { Log.Warning(ex, "[AutoSave] 終了時の後始末に失敗"); }
        }

        /// <summary>
        /// 自動保存完了時のイベントハンドラ
        /// </summary>
        private void OnAutoSaveCompleted(object? sender, AutoSaveEventArgs e)
        {
            // StatusMessage は他の一過性メッセージ用に温存。AutoSave 状態は専用の
            // LastAutoSaveText に出すことで衝突を避ける。
            LastAutoSaveText = DescribeAutoSaveStatus(e);
            LastAutoSaveToolTip = DescribeAutoSaveToolTip(e);
            LastAutoSaveBrush = e.Success ? Brushes.Gray : Brushes.Red;

            // 連続失敗が 3 回以上に達したら Toast でエスカレーション通知。
            // 3 分間隔 × 3 回 = ~9 分間 AutoSave が動作していない計算で、ユーザーに気付かせるべきタイミング。
            if (!e.Success && e.ConsecutiveFailures >= 3)
                ShowToast(DescribeAutoSaveToolTip(e), type: 2);  // Warning
        }

        /// <summary>
        /// ステータスバーの自動保存の表示。失敗は連続の回数と次に試みる時刻を添える
        /// (以前は時刻だけで、失敗が続いているのか、次にいつ試すのかが分からなかった)。
        /// </summary>
        internal static string DescribeAutoSaveStatus(AutoSaveEventArgs e)
        {
            if (e.Success) return $"自動保存: {e.Timestamp:HH:mm:ss}";
            string next = e.NextAttemptAt is { } at ? $"・次は {at:HH:mm} に再試行" : "・自動保存は停止中";
            return $"自動保存失敗 ({e.Timestamp:HH:mm:ss}・{e.ConsecutiveFailures} 回連続{next})";
        }

        /// <summary>自動保存の表示の説明 (ツールチップ・トースト)。失敗は理由と次の試行を書く。</summary>
        internal static string DescribeAutoSaveToolTip(AutoSaveEventArgs e)
        {
            if (e.Success) return $"自動保存の最終結果: {e.Timestamp:HH:mm:ss} に保存しました。";
            string next = e.NextAttemptAt is { } at
                ? $"次は {at:HH:mm} に自動で再試行します。"
                : "自動保存は止まっています。";
            return $"自動保存が {e.ConsecutiveFailures} 回連続で失敗しています。{next}\n"
                 + $"理由: {e.ErrorMessage}\n作業を失わないよう、上書き保存 (Ctrl+S) をお勧めします。";
        }

        /// <summary>
        /// 最近使ったファイルが見つからないとき、一覧から消すかを利用者に選んでもらう。
        ///
        /// 以前は黙って一覧から消していた。ネットワークドライブや外付けドライブが一時的に使えないだけでも
        /// 履歴が恒久的に消えたので、消すのは利用者が選んだときだけにする。残すと「現在アクセスできません」と出る。
        /// </summary>
        private void AskToRemoveMissingFromMru(string? filePath)
        {
            var answer = MessageService.Show(
                $"ファイルが見つかりません。\n{filePath}\n\n"
                + "ネットワークドライブや外付けドライブが一時的に使えないだけなら、つなぎ直すと開けます。\n"
                + "「最近使ったファイル」の一覧から削除しますか？",
                "ファイルが見つかりません", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.Yes && !string.IsNullOrEmpty(filePath))
                _mruService.RemoveFile(filePath);
            else
                _mruService.RefreshAccessibility();
        }

        /// <summary>
        /// MRUリスト変更時のイベントハンドラ
        /// </summary>
        private void OnMruListChanged(object? sender, EventArgs e)
        {
            // ObservableCollectionを更新
            MruItems.Clear();
            foreach (var item in _mruService.Items)
            {
                MruItems.Add(item);
            }
        }

        /// <summary>
        /// MRUからファイルを開く
        /// </summary>
        /// <param name="filePath">ファイルパス</param>
        [RelayCommand]
        public async Task OpenFromMru(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                AskToRemoveMissingFromMru(filePath);
                return;
            }

            // 開く前に、保存していない作業の扱いを確認する。
            // この経路には「最近使ったファイル」だけでなく、ウィンドウへのドラッグ＆ドロップと
            // 起動引数も流れてくる。確認が無いと、それらで作業が確認なしに消えていた。
            if (!await ConfirmDiscardUnsavedWorkAsync())
                return;

            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                var projectData = _fileOperationService.LoadProjectData(filePath);

                if (projectData?.InputModel != null)
                {
                    ApplyLoadedProjectData(projectData, filePath, "読込が完了しました。");
                }
                else
                {
                    var ok = TryLoadInputModelFileUsingInputModelLoader(filePath);
                    if (!ok)
                        throw new InvalidOperationException("ファイル形式が不正です。");
                    return;
                }

                // MRU に追加
                _mruService.AddFile(filePath);

                // 自動保存を開始 (自動保存は常に入力のみ = 軽量。結果は含めない)
                _autoSaveService.Start(CurrentFilePath, CurrentInputModel, null, null);
            }
            catch (Exception ex)
            {
                HandleFileLoadError(ex, filePath);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        /// <summary>
        /// ファイル読込失敗時の共通ハンドラー。例外種別ごとにユーザーフレンドリーなメッセージを表示し、
        /// 互換性問題やファイル不存在の場合は MRU から該当ファイルを除去する。
        /// </summary>
        /// <summary><paramref name="ex"/> とその内側 (InnerException・AggregateException) から、最初の <typeparamref name="T"/> を探す。</summary>
        internal static T? FindInnerException<T>(Exception? ex) where T : Exception
        {
            for (var e = ex; e != null; e = e.InnerException)
            {
                if (e is T found) return found;
                if (e is AggregateException agg)
                    foreach (var inner in agg.InnerExceptions)
                        if (FindInnerException<T>(inner) is T nested) return nested;
            }
            return null;
        }

        private void HandleFileLoadError(Exception ex, string filePath)
        {
            string message;
            bool removeFromMru = false;
            string fileName = !string.IsNullOrEmpty(filePath) ? System.IO.Path.GetFileName(filePath) : "(不明)";

            // 有限でない数値 (NaN・±∞) が入力に書かれていた。保存形式は「NaN」「Infinity」を読めるので、
            // 読み込みの途中で座標などが受け付けずに止まる。JSON の読み込みに包まれて届くことがあるので内側まで見る。
            // ファイル自体は壊れていない (直せば開ける) ので、最近使ったファイルからは外さない。
            var nonFinite = FindInnerException<PileDesign.Common.NonFiniteValueException>(ex);
            if (nonFinite != null)
            {
                message = $"ファイルに有限でない数値 (NaN または無限大) が含まれているため、開けませんでした。\n" +
                          $"{fileName}\n\n" +
                          $"{nonFinite.Message}";
            }
            // 旧バージョンで保存されたファイルとの互換性問題 ($id/$ref のチェーンが現スキーマと不整合)
            else if (ex is System.Text.Json.JsonException jsonRefEx
                && jsonRefEx.Message.Contains("Reference") && jsonRefEx.Message.Contains("was not found"))
            {
                message = $"このファイルは現バージョンと互換性がありません。\n" +
                          $"以前のバージョンで保存された解析結果データの形式が変更されています。\n\n" +
                          $"ファイル: {fileName}\n\n" +
                          $"対応: 例題ファイルから始めて、新しく保存し直してください。\n" +
                          $"このファイルは「最近使ったファイル」一覧から自動的に削除されました。";
                removeFromMru = true;
            }
            else if (ex is System.Text.Json.JsonException)
            {
                message = $"ファイルの JSON 形式が不正です。\n{fileName}\n\n詳細: {ex.Message}";
                removeFromMru = true;
            }
            else if (ex is FileNotFoundException || ex is DirectoryNotFoundException)
            {
                message = $"ファイルが見つかりません。\n{filePath}";
                removeFromMru = true;
            }
            else
            {
                message = $"読込に失敗しました。\n{ex.Message}";
            }

            if (removeFromMru && !string.IsNullOrEmpty(filePath))
            {
                AskToRemoveMissingFromMru(filePath);
                return;
            }
            MessageService.Show(message, "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        /// <summary>
        /// 起動時に自動保存ファイルの復元を確認
        ///
        /// どれを勧めるか (見送り済み・24 時間・元ファイルのほうが新しいもの) は
        /// <see cref="AutoSaveService.FindRestoreCandidate()"/> が決める。
        /// 答えたら (いいえ、または復元できたとき)、同じ作業のそれより古い候補もまとめて見送る。
        /// <b>復元に失敗したら、その 1 件だけを見送って次の候補を続けて案内する。</b>
        /// 以前は失敗しても古い候補をまとめて見送っていたので、最新の自動保存が壊れていると、
        /// 読める古い自動保存まで二度と案内されなくなった。扱った候補はこの起動の中では二度と選ばないので
        /// (見送りの印を付けられなくても)、壊れた候補が何件あっても必ず終わる。
        ///
        /// <para><b>尋ねる前に候補を読み込んで調べ終える</b> (<see cref="RestoreCandidateInspector"/>)。
        /// 読めない候補は尋ねずに見送り、理由を最後にまとめて知らせる。読める候補は、戻る中身と注意を添えて尋ねる。</para>
        /// </summary>
        public void CheckAutoSaveRestore()
        {
            // この起動の中で扱った候補。見送りの印 (名前の変更) は、読み取り専用や他のソフトが掴んでいると
            // 付けられない。そのとき同じ候補が選ばれ直し、エラーと確認が延々と繰り返されないよう、
            // 印を付けられたかどうかに関わらず、ここで除いて次へ進む
            var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // 読めずに候補から外したもの (最後にまとめて知らせる)
            var skipped = new List<(string File, string Problem)>();
            try
            {
                while (true)
                {
                    var candidate = _autoSaveService.FindRestoreCandidate(handled);
                    if (candidate == null)
                        return;
                    handled.Add(candidate.FilePath);

                    var inspection = RestoreCandidateInspector.Inspect(_fileOperationService, candidate.FilePath);
                    if (!inspection.CanRestore)
                    {
                        // 尋ねても復元できない。この 1 件だけを見送り、同じ作業の古い候補を続けて調べる
                        skipped.Add((candidate.FilePath, inspection.Problem ?? "読み込めませんでした。"));
                        _autoSaveService.DismissRestoreCandidate(candidate);
                        continue;
                    }

                    var result = MessageService.Show(DescribeRestoreQuestion(candidate, inspection),
                        "自動保存ファイルの復元",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                    if (result == MessageBoxResult.Yes && !TryRestoreAutoSave(candidate, inspection.Data))
                    {
                        // 読めなかった 1 件だけを見送り、同じ作業の古い候補は残して続けて案内する
                        _autoSaveService.DismissRestoreCandidate(candidate);
                        continue;
                    }

                    // いいえ、または復元できた: この候補と同じ作業の古い候補をまとめて見送る
                    // (データは残すので手動復元可能)。1 件だけだと、次の起動で 1 つ古いものを勧め続ける。
                    _autoSaveService.DismissRestoreCandidatesUpTo(candidate);
                    return;
                }
            }
            finally
            {
                if (skipped.Count > 0)
                    MessageService.Show(RestoreCandidateInspector.DescribeSkipped(skipped),
                        "自動保存ファイルの復元", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>復元を尋ねる文。戻る中身と、開く前に分かっている注意を添える。</summary>
        internal static string DescribeRestoreQuestion(AutoSaveService.RestoreCandidate candidate,
            RestoreCandidateInspector.Inspection inspection)
            => $"自動保存されたファイルが見つかりました。\n\n" +
               $"保存日時: {candidate.SavedAt:yyyy/MM/dd HH:mm:ss}\n" +
               $"ファイル: {System.IO.Path.GetFileName(candidate.FilePath)}\n" +
               $"場所: {System.IO.Path.GetDirectoryName(candidate.FilePath)}\n" +
               (string.IsNullOrEmpty(candidate.SourceFilePath) ? "" : $"元のファイル: {candidate.SourceFilePath}\n") +
               "\n復元できる内容:\n" + string.Join("\n", inspection.Contents.Select(c => "・" + c)) + "\n" +
               (inspection.Cautions.Count == 0 ? ""
                   : "\n注意:\n" + string.Join("\n", inspection.Cautions.Select(c => "・" + c)) + "\n") +
               $"\nこのファイルを復元しますか？\n" +
               $"（この作業のこれより前の自動保存は、次回から案内しません）";

        /// <summary>
        /// 自動保存ファイルを読み込んで復元する。できなければ理由を知らせて false。
        ///
        /// 復元した作業は<b>未保存</b>として扱う。読み込みは通常のファイルを開くのと同じ処理を通り、
        /// そこで「保存していない作業は無い」に戻る。以前はそのままだったので、復元してすぐ閉じても
        /// 「保存しますか？」が出ず、正常終了の後始末でこのセッションの自動保存も確認済みになった。
        /// 復元した内容はどこにも正式には保存されておらず (元ファイルは古いまま)、そのまま消えていた。
        /// </summary>
        /// <param name="preloaded">起動時の確認で読み込んで調べ終えた中身 (あれば読み直さない)。</param>
        internal bool TryRestoreAutoSave(AutoSaveService.RestoreCandidate candidate, Models.ProjectData? preloaded = null)
        {
            try
            {
                var projectData = preloaded ?? _fileOperationService.LoadProjectData(candidate.FilePath);
                if (projectData?.InputModel != null)
                {
                    // 復元後の保存先は、自動保存ファイルに記録した元ファイルのフルパスを使う。
                    // 以前は自動保存ファイル名から "Foo.pdj" という相対パスを組み立てていたため、
                    // Ctrl+S が元ファイルではなくカレントディレクトリの同名ファイルへ書き、
                    // 利用者は保存できたと思い込んだまま元ファイルが古いまま残っていた。
                    // 記録が無い (旧い自動保存ファイル) か、元ファイルが移動・削除されていれば
                    // null にして、次の保存を「名前を付けて保存」に倒す。
                    var sourceFilePath = projectData.SourceFilePath;
                    if (string.IsNullOrEmpty(sourceFilePath) || !System.IO.File.Exists(sourceFilePath))
                        sourceFilePath = null;

                    ApplyLoadedProjectData(projectData, sourceFilePath, "自動保存ファイルの復元が完了しました。");

                    // 元ファイル (またはどこか) へ明示的に保存するまで、未保存のままにする
                    MarkUnsavedWork();

                    // 復元後は自動保存を開始 (自動保存は常に入力のみ = 軽量。結果は含めない)。
                    // 元ファイルが分からない場合も、名前の無いセッションとして回し続ける。
                    _autoSaveService.Start(CurrentFilePath, CurrentInputModel, null, null);
                }
                else
                {
                    throw new InvalidOperationException("自動保存ファイルに入力データが含まれていません。");
                }
                return true;
            }
            catch (Exception ex)
            {
                // 有限でない数値で止まったときは、包んだ外側ではなく理由 (どの欄か) を見せる
                var reason = FindInnerException<PileDesign.Common.NonFiniteValueException>(ex) ?? ex;
                MessageService.ShowError($"自動保存ファイルの復元に失敗しました。\n" +
                    "この自動保存ファイルは次回から案内しません。同じ作業のひとつ前の自動保存があれば、続けて案内します。",
                    reason, "エラー");
                return false;
            }
        }

        // ==================== InputNode 管理機能 ====================

        /// <summary>
        /// 選択中の一般節点
        /// </summary>
        private InputNode? _selectedInputNode;
        public InputNode? SelectedInputNode
        {
            get => _selectedInputNode;
            set => SetProperty(ref _selectedInputNode, value);
        }

        /// <summary>
        /// 一般節点を追加
        /// </summary>
        [RelayCommand]
        private void AddInputNode()
        {
            if (CurrentInputModel?.InputNodes == null) return;


            // 次の節点位置を決定
            Point3D nextPoint3D;
            if (CurrentInputModel.InputNodes.Count == 0)
            {
                // 一点目は(0, 0, ΔZc=1.0)に配置
                nextPoint3D = new Point3D(0, 0, 1.0);
            }
            else
            {
                // 二点目以降は直前の一般節点からX方向に7.2mオフセット
                var lastNode = CurrentInputModel.InputNodes.Last();
                nextPoint3D = new Point3D(lastNode.X, lastNode.Y, lastNode.Z) + new Vector3D() { X = 7.2 };
            }

            var newNode = new InputNode
            {
                No = CurrentInputModel.InputNodes.Count + 1,
                Type = NodeType.General,
                X = nextPoint3D.X,
                Y = nextPoint3D.Y,
                Z = nextPoint3D.Z
            };

            if (!ConfirmDiscardInvalidatedByInputChange(true)) return;
            var before = CaptureInputEdit();
            CurrentInputModel.InputNodes.Add(newNode);
            CompleteInputEdit(before);
        }

        /// <summary>
        /// 重複一般節点を削除（同一座標の節点を統合し、梁要素の参照を付け替える）
        /// </summary>
        [RelayCommand]
        private void DeleteDuplicateInputNodes()
        {
            if (CurrentInputModel?.InputNodes == null) return;


            const double tol = 1e-6;
            var nodes = CurrentInputModel.InputNodes;
            var mergeMap = DuplicateNodePlanner.Build(nodes.ToArray(), tol);
            var toRemove = nodes.Where(n => mergeMap.ContainsKey(n.UniqueId)).ToList();

            if (toRemove.Count == 0)
            {
                ShowToast("重複する一般節点はありませんでした。");
                return;
            }

            Guid Resolve(Guid id) => mergeMap.GetValueOrDefault(id, id);
            foreach (var beam in CurrentInputModel.FoundationBeamInput?.Beams ?? [])
                if (beam.NodeI_Type == NodeReferenceType.GeneralNode && beam.NodeJ_Type == NodeReferenceType.GeneralNode &&
                    beam.NodeI_Id != beam.NodeJ_Id && Resolve(beam.NodeI_Id) == Resolve(beam.NodeJ_Id))
                { MessageService.Show("節点を統合すると長さ0の梁が発生します。接続を確認してください。節点は変更しません。"); return; }
            if (!ConfirmDiscardInvalidatedByInputChange(true)) return;
            var before = CaptureInputEdit();

            // 梁要素の参照を付け替え
            var beams = CurrentInputModel.FoundationBeamInput?.Beams;
            if (beams != null)
            {
                foreach (var beam in beams)
                {
                    if (beam.NodeI_Type == NodeReferenceType.GeneralNode &&
                        mergeMap.TryGetValue(beam.NodeI_Id, out var newI))
                    {
                        beam.NodeI_Id = newI;
                    }
                    if (beam.NodeJ_Type == NodeReferenceType.GeneralNode &&
                        mergeMap.TryGetValue(beam.NodeJ_Id, out var newJ))
                    {
                        beam.NodeJ_Id = newJ;
                    }
                }
            }

            // 重複節点を削除
            foreach (var node in toRemove)
                nodes.Remove(node);

            // 番号を振り直し
            for (int i = 0; i < nodes.Count; i++)
                nodes[i].No = i + 1;

            CompleteInputEdit(before);

            MessageService.Show(
                $"{toRemove.Count} 個の重複一般節点を削除しました。",
                "重複節点削除", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// 選択した一般節点をコピー
        /// </summary>
        [RelayCommand]
        private void CopyInputNode(InputNode? sourceNode)
        {
            if (sourceNode == null || !CurrentInputModel.InputNodes.Contains(sourceNode)) return;

            var newNode = new InputNode
            {
                No = CurrentInputModel.InputNodes.Count + 1,
                Type = sourceNode.Type,
                X = sourceNode.X,
                Y = sourceNode.Y,
                Z = sourceNode.Z,
                LinkedPileNo = sourceNode.LinkedPileNo
            };

            if (!ConfirmDiscardInvalidatedByInputChange(true)) return;
            var before = CaptureInputEdit();
            CurrentInputModel.InputNodes.Add(newNode);
            CompleteInputEdit(before);
        }

        /// <summary>
        /// 一般節点を削除 (接続された一般梁要素もカスケード削除)
        /// </summary>
        [RelayCommand]
        private void DeleteInputNode(InputNode? node)
        {
            if (node == null || !CurrentInputModel.InputNodes.Contains(node)) return;

            // 接続されている一般梁要素を抽出 (NodeI/J_Type=GeneralNode かつ Id が一致するもの)
            var beams = CurrentInputModel.FoundationBeamInput?.Beams;
            var connectedBeams = beams?
                .Where(b => b != null
                            && ((b.NodeI_Type == NodeReferenceType.GeneralNode && b.NodeI_Id == node.UniqueId)
                             || (b.NodeJ_Type == NodeReferenceType.GeneralNode && b.NodeJ_Id == node.UniqueId)))
                .ToList() ?? new List<FoundationBeam>();

            string confirmMsg;
            if (connectedBeams.Count > 0)
            {
                var beamNos = connectedBeams.Select(b => beams!.IndexOf(b) + 1).OrderBy(n => n).ToList();
                string list = string.Join(", ", beamNos.Take(20).Select(n => $"#{n}"));
                if (beamNos.Count > 20) list += $" ほか {beamNos.Count - 20} 件";
                confirmMsg = $"節点 No.{node.No} を削除します。\n" +
                             $"同時に接続された一般梁要素 {beamNos.Count} 本 ({list}) も削除されます。\n" +
                             $"よろしいですか?";
            }
            else
            {
                confirmMsg = $"節点 No.{node.No} を削除してもよろしいですか？";
            }

            var result = MessageService.Show(
                confirmMsg,
                connectedBeams.Count > 0 ? "削除確認" : "確認",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);

            if (result == MessageBoxResult.OK)
            {
                // Undo スナップショットは「削除前」の状態を保存する必要があるため、
                // 実際の Remove 操作より先に呼ぶ。
                if (!ConfirmDiscardInvalidatedByInputChange(true)) return;
                var before = CaptureInputEdit();

                // 接続梁を先に除去 → 節点を除去
                if (beams != null)
                {
                    foreach (var beam in connectedBeams)
                        beams.Remove(beam);
                }
                CurrentInputModel.InputNodes.Remove(node);
                CompleteInputEdit(before);
            }
        }

    }
}
