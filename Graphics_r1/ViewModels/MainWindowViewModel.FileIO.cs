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
    // MainWindowViewModel partial: ファイル入出力（保存/新規/読込プロトコル・材料オプション同期・解析状態復元・docx/3dm/DXF/MGT エクスポート）
    public partial class MainWindowViewModel
    {
        // 名前をつけて保存
        [RelayCommand]
        public async Task SaveInputModelFileAs() => await SaveInputModelFileAsCoreAsync();

        /// <summary>
        /// 「名前を付けて保存」の本体。<b>保存できたかどうかを返す</b>。
        ///
        /// 呼び出し側が結果を見ないと、保存ダイアログをキャンセルした場合や保存に失敗した
        /// 場合まで「保存した」ものとして先へ進んでしまう (未保存のまま新規作成・終了)。
        /// コマンド (<see cref="SaveInputModelFileAs"/>) は戻り値を持てないので本体を分ける。
        /// </summary>
        internal async Task<bool> SaveInputModelFileAsCoreAsync()
        {
            var saveFileDialog = new SaveFileDialog
            {
                Filter = "PileDesign プロジェクト (*.pdj)|*.pdj|JSON Files (*.json)|*.json|All Files (*.*)|*.*",
                DefaultExt = "pdj"
            };

            if (saveFileDialog.ShowDialog() != true)
                return false;   // 保存ダイアログをキャンセル

            // 保存先は書き込みが成功してから切り替える (SaveProjectToAsync 参照)
            return await SaveProjectToAsync(saveFileDialog.FileName);
        }

        [RelayCommand]
        public async Task SaveInputModelFile() => await SaveInputModelFileCoreAsync();

        /// <summary>
        /// 「上書き保存」の本体。<b>保存できたかどうかを返す</b>
        /// (理由は <see cref="SaveInputModelFileAsCoreAsync"/> を参照)。
        /// </summary>
        internal async Task<bool> SaveInputModelFileCoreAsync()
        {
            if (string.IsNullOrEmpty(CurrentFilePath))
                return await SaveInputModelFileAsCoreAsync();
            return await SaveProjectToAsync(CurrentFilePath);
        }

        /// <summary>
        /// 手動保存 (上書き保存・名前を付けて保存) の共通の本体。成功・失敗のあとの状態の動かし方を 1 か所に置く。
        ///
        /// <para>以前は 2 つの保存がそれぞれ同じ手順を写し持っていて、成功したあとの扱いが食い違っていた。
        /// 名前を付けて保存は「最近使ったファイル」に足して自動保存を新しい保存先で始め直すのに、上書き保存は
        /// どちらもしなかった (自動保存から復元して上書き保存したファイルが、一覧に載らなかった)。</para>
        ///
        /// <para>成功したとき (この順で):</para>
        /// <list type="number">
        /// <item>保存のあいだにプロジェクトが差し替わっていたら何もしない (<see cref="ProjectReplacedDuringSave"/>)。</item>
        /// <item>保存先を切り替える (書き込みが成功してから。先に切り替えると、書けなかった保存先を
        ///   次の上書き保存・自動保存・タイトルが「いまのファイル」として扱う)。</item>
        /// <item>保存を始めた時点までの作業を保存済みにする (そのあとの編集・解析は未保存のまま)。</item>
        /// <item>「最近使ったファイル」の先頭に置き、自動保存をこの保存先で始め直す (自動保存は常に入力のみ)。</item>
        /// </list>
        /// <para>失敗したときは保存先も未保存の印も動かさず、理由を知らせる。自動保存・緊急保存は
        /// <see cref="AutoSaveService"/> が同じ役割 (成功・失敗・次の試行の知らせ) を受け持つ。</para>
        /// </summary>
        internal async Task<bool> SaveProjectToAsync(string path)
        {
            using var perf = PileDesign.Common.PerfLog.Measure("保存", CurrentInputModel?.PileLayoutItems?.Count ?? 0, "本の杭",
                PileDesign.Common.PerfLog.Conditions(piles: CurrentInputModel?.PileLayoutItems?.Count ?? 0,
                    elements: CurrentModel?.Beams?.Count, format: "プロジェクトファイル (JSON)"));
            int generationAtSaveStart = UnsavedWorkGeneration;
            int projectAtSaveStart = ProjectGeneration;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                StatusMessage = "保存中...";
                // 解析結果保存フラグ OFF の場合は AnaModel/VerticalBeamCaseResults を null にして
                // 入力のみの軽量ファイルとして保存する
                var anaModelToSave = IsSaveAnalysisResultsManual ? CurrentModel : null;
                var vbcrToSave = IsSaveAnalysisResultsManual ? VerticalBeamCaseResults : null;
                string? nonFinite = await _fileOperationService.SaveProjectDataAsync(path, CurrentInputModel, anaModelToSave, vbcrToSave,
                    CurrentResultSet?.InputSnapshot, CurrentResultSet?.CapturedAt,
                    Models.PileFemLinkTable.Build(CurrentResultSet?.InputSnapshot, CurrentResultSet?.AnaModel),
                    IsElementSplit,
                    InputChangedSinceAnalysis,
                    analysisRunRecords: CurrentResultSet?.RunRecords,
                    staleSettlementResults: SettlementAnalysisKeys(_staleSettlementAnalyses),
                    horizontalAnalysisSummaryText: DocxOutput?.LastAnalysisSummaryText);
                if (ProjectReplacedDuringSave(projectAtSaveStart, path))
                    return false;
                CurrentFilePath = path;
                ShowToast("保存が完了しました。");
                WarnIfSavedNonFinite(nonFinite);
                // 保存を始めたあとの編集・解析はファイルに入っていないので、あれば未保存のまま残す
                MarkWorkSavedAsOf(generationAtSaveStart);

                _mruService.AddFile(CurrentFilePath);
                _autoSaveService.Start(CurrentFilePath, CurrentInputModel, null, null);
                return true;
            }
            catch (Exception ex)
            {
                MessageService.ShowSaveFailed("プロジェクトファイル", ex);
                return false;
            }
            finally
            {
                StatusMessage = "準備完了";
                Mouse.OverrideCursor = null;
            }
        }

        /// <summary>計算書で作成できずに省いた図・表を知らせる文面。</summary>
        internal static string DescribeOmittedReportItems(IReadOnlyList<string> items)
            => $"計算書は作成しましたが、次の {items.Count} 件の図・表を作成できなかったため省きました。\n"
               + "計算書の該当位置に赤字で「作成できませんでした」と記しています。\n\n"
               + string.Join("\n", items.Take(15).Select(i => "・" + i))
               + (items.Count > 15 ? $"\n…ほか {items.Count - 15} 件" : "")
               + "\n\n理由はログに記録しています (ヘルプ タブ → バージョン情報 → ログフォルダを開く)。";

        /// <summary>
        /// 保存した入力に NaN・無限大があれば、保存は済ませたうえで警告として知らせる。
        ///
        /// 手動保存は作業を失わないよう NaN で止めない。以前は調べもしなかったので、自動保存では
        /// 箇所を示して止まる値の異常に、手動保存だけの利用者は気付く手掛かりが無かった。
        /// </summary>
        private static void WarnIfSavedNonFinite(string? location)
        {
            if (location == null) return;
            MessageService.Show(Services.FileOperationService.DescribeSavedNonFinite(location),
                "保存しました (値の確認)", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>
        /// 保存の途中で別のプロジェクトを開いたか (新規作成・読み込み・計算例ロード)。開いていれば true。
        ///
        /// ファイルに書いたのは保存を始めたときのプロジェクトなので、いまのプロジェクトの保存先・
        /// 未保存の印・自動保存・最近使ったファイルには触れない。完了とファイル名だけ知らせる。
        /// 呼び出し側は「いまの作業を保存できた」とは扱わないこと (false を返す)。
        /// 「保存しますか？」の「はい」から来た場合、ここで true を返すと、保存のあいだに開いた
        /// プロジェクトを確認なしに捨てて先へ進んでしまう。
        /// </summary>
        private bool ProjectReplacedDuringSave(int projectAtSaveStart, string savedPath)
        {
            if (ProjectGeneration == projectAtSaveStart)
                return false;

            ShowToast($"「{Path.GetFileName(savedPath)}」の保存が完了しました。保存中に開いたプロジェクトは保存していません。");
            return true;
        }

        /// <summary>
        /// 現在の作業を捨ててよいか確認する。捨ててよい (または保存できた) なら true。
        ///
        /// 「新規作成」だけがこの確認を持っていて、<b>ファイルを開く・最近使ったファイル・
        /// ドラッグ＆ドロップ・起動引数</b>は素通りしていた。数時間の入力が確認なしに消える。
        /// 4 経路で同じ確認を使うためにここへ集約する。
        /// </summary>
        internal async Task<bool> ConfirmDiscardUnsavedWorkAsync()
        {
            if (!HasUnsavedWork) return true;

            var result = MessageService.Show(
                "現在のデータを保存しますか？",
                "確認",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (result == MessageBoxResult.Cancel) return false;
            // 「はい」は保存できたときだけ先へ進む。キャンセル・失敗で進むと作業が消える。
            if (result == MessageBoxResult.Yes) return await SaveInputModelFileCoreAsync();
            return true;   // 「いいえ」= 破棄して続行
        }

        /// <summary>
        /// 入力を初期化して新規作成する。
        ///
        /// 「保存しますか？」に「はい」と答えたときは、<b>保存の完了を待ってから</b>
        /// Reset する。await せずに Reset すると、保存処理が同一インスタンスを
        /// Task.Run で直列化するため、空になったモデルがそのまま上書き保存され得た。
        /// </summary>
        [RelayCommand]
        public async Task NewInputModelFile()
        {
            // 保存していない作業が無ければ確認しない (起動直後に新規作成した場合など)。
            // 「はい」で保存をキャンセル・失敗したときも、ここで止まる。
            if (!await ConfirmDiscardUnsavedWorkAsync())
                return;

            // 自動保存を停止
            _autoSaveService.Stop();

            CurrentInputModel.Reset();

            // 解析に由来する状態をすべて捨てる。CurrentModel だけ null にしていた頃は、
            // 解析済みフラグと結果セットが残り、新規作成したのに前のモデルの結果が
            // グラフ・結果テーブル・ステータスバーに出ていた。
            ClearAllAnalysisState(includeElementSplit: true);

            CurrentFilePath = null;
            LoadedExampleName = null;  // 新規作成時はタイトルバーを [新規] に戻す

            // バイリニアコンクリート・オプションを既定 (false) へ戻し、キャッシュを破棄
            ApplyConcreteModelOptions();

            // 名前の無いセッションとして自動保存を回し直す。
            // 上の Stop() のままにすると、新規作成のあとに入力した内容は自動保存も
            // 緊急保存も対象外になる (落ちると全部消える)。
            _autoSaveService.Start(null, CurrentInputModel, null, null);

            // 前のプロジェクトの履歴を捨て、初期状態を Undo の起点にする (読込と同じ)。
            // 以前は履歴を残したので、新規作成のあとの「元に戻す」で前のプロジェクトの入力が戻ってきた。
            _undoManager.Clear();
            SaveUndoState();

            // 新規作成の直後は失うものが無い。SaveUndoState は全編集の集約点で未保存と「再解析が必要」の印を立てるので、
            // そのあとで戻す。以前は戻す処理 (MarkProjectReplaced) を先に呼んでいたので、作ったばかりの新規を
            // 閉じる・開き直すだけで「現在のデータを保存しますか？」と聞いていた
            MarkProjectReplaced();
            RestoreInputChangedSinceAnalysis(false);
            RestoreSettlementStale(SettlementAnalyses.None);

            UpdateWindowImmediate();
        }

        /// <summary>
        /// ファイル読込後の共通プロトコル。CurrentInputModel と CurrentModel を事前に設定してから呼ぶ。
        /// ProjectData 経由/InputModel 単体の両パスで同一のセットアップを実行することで
        /// 呼び忘れによる不具合（ComboBox が空白になる・Undo 履歴が残る等）を防ぐ。
        /// </summary>
        /// <param name="projectData">ProjectData 由来ロードの場合は非 null。InputModel 単体ロードの場合は null。</param>
        /// <param name="filePath">UI 表示用ファイルパス。Untitled/未確定の場合は null 可。</param>
        /// <param name="successMessage">読込成功時にトースト表示するメッセージ。</param>
        /// <summary>
        /// 基本設定のバイリニアコンクリート・オプション（引張無視 / 圧縮 0.85·Gsi·Fc）を
        /// 静的な <see cref="Models.InputData.ConcreteModelOptions"/> へ同期し、影響する全キャッシュを破棄する。
        ///
        /// これらのオプションは安全限界 NM 曲線だけでなく M-φ（→ 非線形 FEM 解析）にも効くため、
        /// 値を反映するには M-φ 静的キャッシュと各断面の NM/降伏/ひび割れキャッシュの両方をクリアする必要がある。
        /// モデル読込・新規作成・例題読込・基本設定での変更時に呼ぶ。
        /// </summary>
        /// <summary>
        /// 入力モデルの設定から決まるプロセス共有の状態 (材料のオプション・地震時軸力の入力モード) を、指定した入力のものへそろえる。
        /// 対応表はここ 1 か所。計算例の組み立ても、画面の入力へ差し替える前の断面計算のためにこれを使う
        /// (写しを持つと、オプションを足したときに片方だけ取り残される)。
        /// </summary>
        internal static void SyncStaticOptionsFor(InputModel? input)
        {
            Common.AxialForceModeContext.IsVariationMode = input?.IsAxialForceVariationMode ?? false;
            var f = input?.FundamentalInput;
            Models.InputData.ConcreteModelOptions.IgnoreTensileStrength = f?.IgnoreConcreteTensileStrength ?? false;
            Models.InputData.ConcreteModelOptions.UseReducedCompression = f?.UseReducedConcreteCompressiveStrength ?? false;
            Models.InputData.ConcreteModelOptions.RebarYieldAt11F = f?.RebarYieldAt11F ?? false;
            Models.InputData.ConcreteModelOptions.SteelPipeYieldAt11F = f?.SteelPipeYieldAt11F ?? false;
            Models.InputData.ConcreteModelOptions.UseUnitGsiForConcreteE = f?.UseUnitGsiForConcreteE ?? false;
            Models.InputData.ConcreteModelOptions.UseGuideYoungsModulus = f?.UseGuideYoungsModulus ?? false;
            Models.InputData.ConcreteModelOptions.UseNotification1113Compression = f?.UseNotification1113Compression ?? false;
            Models.InputData.ConcreteModelOptions.UseNotification1113Shear = f?.UseNotification1113Shear ?? false;
            Models.InputData.ConcreteModelOptions.UseInsituUltimateEFunction = f?.UseInsituUltimateEFunction ?? false;
            Models.InputData.ConcreteModelOptions.UseFiberMPhi = f?.UseFiberMPhi ?? false;
            Models.InputData.ConcreteModelOptions.UseUltimateStrain5000ForSteelPipeConcrete =
                f?.UseUltimateStrain5000ForSteelPipeConcrete ?? false;
            Models.InputData.ConcreteModelOptions.ExcludeRebarFromAllowableLimitForSteelPipeConcrete =
                f?.ExcludeRebarFromAllowableLimitForSteelPipeConcrete ?? false;
            Models.InputData.ConcreteModelOptions.UseFiberNMForSteelPipeConcrete =
                f?.UseFiberNMForSteelPipeConcrete ?? true;
            Models.InputData.ConcreteModelOptions.ConsiderSteelPipeColumnBuckling =
                f?.ConsiderSteelPipeColumnBuckling ?? true;
            Models.InputData.ConcreteModelOptions.Notification1113CompressionCase = f?.Notification1113CompressionCase ?? 1;
            Models.InputData.ConcreteModelOptions.ScUltimateShearBeta1 = f?.ScUltimateShearBeta1
                ?? Models.InputData.ConcreteModelOptions.DefaultScUltimateShearBeta1;
            Models.InputData.ConcreteModelOptions.ScUltimateShearBeta2 = f?.ScUltimateShearBeta2
                ?? Models.InputData.ConcreteModelOptions.DefaultScUltimateShearBeta2;

            // M-φ 静的キャッシュ（全断面共有）
            PileSection.ClearMphiCache();
        }

        public void ApplyConcreteModelOptions()
        {
            SyncStaticOptionsFor(CurrentInputModel);

            // 各断面の Ec と諸元。曲線のキャッシュは断面が自分で捨てる
            // (ConcreteModelOptions.Version の判定)。ここでたどれるのは現在の入力モデルだけで、
            // ダイアログが編集している複製の断面には届かないため、たどる方式には頼らない。
            if (CurrentInputModel?.PileBodies != null)
            {
                foreach (var pb in CurrentInputModel.PileBodies)
                {
                    if (pb?.PileBodySegments == null) continue;
                    foreach (var seg in pb.PileBodySegments)
                    {
                        var sec = seg?.PileSection;
                        if (sec == null) continue;
                        // ξ→Ec オプションは PileSection.ConcreteE（諸元表示・EA/EI）にも効くため、
                        // 場所打ち系（既製杭以外＝式ベース Ec）で再計算し諸元も更新する。
                        if (sec.PileBodyType != PileTypeNames.PrecastConcrete)
                        {
                            sec.RecalculateConcreteE();
                            sec.SetSpecs();
                        }
                        else
                        {
                            // 既製杭: 鋼材のヤング係数をカタログの値・指針値の設定に合わせ直す
                            // (以前は製品を選んだときにしか当てておらず、設定を切り替えても入力済みの断面は変わらなかった)
                            sec.ReapplyPrecastSteelYoungsModulus();
                            sec.SetSpecs();
                        }
                    }
                }
            }

            // 鋼管杭の座屈長 (液状化区間の長さ) を今の入力から求め直す。以前の版で「柱座屈を考慮しない」のまま
            // 保存したファイルは 0 が入っており、設定を切り替えても杭要素分割をやり直すまで戻らなかった
            CurrentInputModel?.RefreshSteelPipeBucklingLengths();

            // 解析済みの結果を表示したままオプションを変えると、応答値は解析時・限界曲線は今の
            // オプション、という混ざった表示になる。ステータスに出して気付けるようにする。
            NotifyMaterialOptionsSignatureChanged();
        }

        /// <summary>
        /// 読み込んだ <see cref="Models.ProjectData"/> を現在のモデルへ反映する。
        ///
        /// 以前は呼び出し側が <c>CurrentInputModel = projectData.InputModel</c> を代入した<b>あと</b>で
        /// <see cref="ApplyPostLoadProtocol"/> を走らせていた。そのため
        ///
        /// <list type="bullet">
        /// <item>無関係な JSON を開くと <c>InputModel</c> が null のまま代入され、以後 NullReference の連鎖になる
        ///   (<c>Deserialize</c> は JSON オブジェクトでありさえすれば非 null を返すので、
        ///    呼び出し側の <c>projectData == null</c> 分岐は成立しない)</item>
        /// <item>移行処理の途中で例外が出ると、前の入力は既に捨てられていて元に戻せない</item>
        /// </list>
        ///
        /// という形で<b>読込に失敗すると編集中の作業まで失われて</b>いた。
        /// ここで先に中身を検査し、失敗したら読込前の入力へ戻す。
        /// </summary>
        internal void ApplyLoadedProjectData(Models.ProjectData projectData, string? filePath, string successMessage)
        {
            if (projectData.InputModel == null)
                throw new InvalidOperationException("ファイル形式が不正です。入力データが含まれていません。");

            var previousInput = CurrentInputModel;
            var previousAnaModel = CurrentModel;
            var previousFilePath = CurrentFilePath;
            var previousResultSet = CurrentResultSet;
            // 解析の状態と「再解析が必要」の記録も読込の途中で書き換わる (RestoreAnalysisState・読込の仕上げ)。
            // 以前は入力と結果セットだけを戻していたので、失敗すると前の作業が杭要素分割済みでなくなったり、
            // 開こうとしたファイルの解析済みの印が前の作業に残ったりした
            var previousAnalysisState = (
                ElementSplit: IsElementSplit, Horizontal: IsHorizontalAnalysisDone, Vertical: IsVerticalAnalysisDone,
                Group: IsGroupPileSettlementAnalysisDone, VerticalBeam: IsVerticalBeamAnalysisDone,
                VerticalBeamResults: VerticalBeamCaseResults,
                Changed: InputChangedSinceAnalysis, HorizontalChanged: HorizontalInputChanged, Settlement: CaptureSettlementStale(),
                HorizontalEdits: _editsSinceHorizontal.ToList(),
                AnalysisSignature: _analysisInputSignature, HorizontalSignature: _horizontalInputSignature,
                SummaryText: DocxOutput?.LastAnalysisSummaryText);

            try
            {
                CurrentInputModel = projectData.InputModel;
                CurrentModel = projectData.AnaModel;
                ApplyPostLoadProtocol(projectData, filePath, successMessage);
            }
            catch
            {
                // 読込前の状態へ戻す。CurrentInputModel の setter が購読を張り直すので、
                // 戻したモデルの編集は再びメイン画面に反映される。
                CurrentInputModel = previousInput;
                CurrentModel = previousAnaModel;
                CurrentFilePath = previousFilePath;
                CurrentResultSet = previousResultSet;
                var s = previousAnalysisState;
                IsElementSplit = s.ElementSplit;
                IsHorizontalAnalysisDone = s.Horizontal;
                IsVerticalAnalysisDone = s.Vertical;
                IsGroupPileSettlementAnalysisDone = s.Group;
                IsVerticalBeamAnalysisDone = s.VerticalBeam;
                VerticalBeamCaseResults = s.VerticalBeamResults;
                InputChangedSinceAnalysis = s.Changed;
                HorizontalInputChanged = s.HorizontalChanged;
                RestoreSettlementStale(s.Settlement);
                _editsSinceHorizontal.Clear(); _editsSinceHorizontal.AddRange(s.HorizontalEdits);
                _analysisInputSignature = s.AnalysisSignature;
                _horizontalInputSignature = s.HorizontalSignature;
                if (DocxOutput != null) DocxOutput.LastAnalysisSummaryText = s.SummaryText;
                if (previousInput != null)
                {
                    // 静的な材料オプションと軸力モードは InputModel の外にあるので、明示的に戻す。
                    ApplyConcreteModelOptions();
                    Common.AxialForceModeContext.IsVariationMode = previousInput.IsAxialForceVariationMode;
                }
                OnPropertyChanged(nameof(CurrentInputModel));
                throw;
            }
        }

        /// <summary>
        /// 読み込んだ入力の地盤の標高を GL からの深さに合わせ、直したものを「地盤No.n: 項目」の形で返す (無ければ空)。
        /// 直した地盤を使う土層-杭セットは、分割を保ったまま地盤ばね・支持力を組み直す。
        /// </summary>
        internal static List<string> SyncGroundAltitudesOnLoad(InputModel? model)
        {
            var result = new List<string>();
            if (model?.GroundsInput == null) return result;
            var changedGrounds = new HashSet<GroundInput>(ReferenceEqualityComparer.Instance);

            // 地盤の値を書き換えると、地盤の変更の監視が土層-杭セットの作り直しを予約し、保存していた要素分割 (利用者が
            // 足した分割点) を捨てた (2026-10-24 のレビュー)。直すあいだは通知を止め、作り直しは予約しない。
            // 代わりに下で、今の節点に直した地層の境を足して組み直す
            model.SuppressNotifications();
            try
            {
                for (int i = 0; i < model.GroundsInput.Count; i++)
                {
                    var ground = model.GroundsInput[i];
                    var fixes = ground?.SyncAltitudesFromGLDepths() ?? [];
                    if (fixes.Count == 0) continue;
                    changedGrounds.Add(ground!);
                    result.Add($"地盤No.{i + 1}: {string.Join("・", fixes)}");
                }
                if (changedGrounds.Count == 0) return result;
                foreach (var sp in model.ElementDivision?.SoilPiles ?? [])
                {
                    if (sp?.GroundInput == null || sp.ZDataItems == null || sp.PileBodyInput == null) continue;
                    // 杭の土層-杭セットは地盤の実体を共有している (読込で $ref が解かれる)。共有していなくても番号で引き直す
                    var ground = model.GroundAt(sp.GroundNo) ?? sp.GroundInput;
                    if (!changedGrounds.Contains(ground) && !changedGrounds.Contains(sp.GroundInput)) continue;
                    sp.GroundInput = ground;
                    sp.OnZDataItemsChanged(KeepDivisionAndAddLayerBoundaries(sp, ground));
                }
            }
            finally
            {
                model.ResumeNotificationsQuiet();
            }
            return result;
        }

        /// <summary>
        /// 読み込んだ入力の土層-杭セットの派生値 (先端支持力度・周面摩擦力・水平地盤反力) を、要素分割と手入力
        /// (kh0・荷重面等価径) を保ったまま今の計算で導き直し、保存されていた値と違ったものを「No.n: 項目 前 → 後」の形で返す。
        ///
        /// <para>支持力度 (Qpu) などは保存される値で、読込では導き直していなかった。前の版の誤った計算 (例: 平均 N 値の
        /// 範囲端の誤差で 4200 kN/m²、正しくは 3000) を保存したファイルは、平均 N 値の表示だけが直り、支持力・検定は
        /// 古い値のまま残った (2026-10-24 のレビュー)。解析したときの入力の控えは、その結果を解いたときのまま残す。</para>
        /// </summary>
        internal static List<string> RefreshSoilPileDerivedValuesOnLoad(InputModel? model)
        {
            var changes = new List<string>();
            var sets = model?.ElementDivision?.SoilPiles;
            if (model == null || sets == null || sets.Count == 0) return changes;

            static bool Differs(double a, double b) => !(Math.Abs(a - b) <= 1e-9 * Math.Max(1.0, Math.Max(Math.Abs(a), Math.Abs(b))));
            static double[] Springs(SoilPile sp) => (sp.HorizontalSoilReactions ?? [])
                .SelectMany(r => new[] { r.Kh0, r.PyFrontTop, r.PyFrontBtm, r.PyRearTop, r.PyRearBtm }).ToArray();

            model.SuppressNotifications();
            try
            {
                for (int i = 0; i < sets.Count; i++)
                {
                    var sp = sets[i];
                    if (sp?.GroundInput == null || sp.PileBodyInput == null || sp.ZDataItems == null || sp.ZDataItems.Count < 2) continue;
                    double qpu = sp.Qpu, rfu = sp.Rfu;
                    var springs = Springs(sp);
                    try { sp.UpdateProperties(); }
                    catch (Exception ex)
                    {
                        Serilog.Log.Warning(ex, "[読込] 土層-杭セット No.{No} の派生値を求め直せませんでした", i + 1);
                        continue;
                    }
                    var parts = new List<string>();
                    if (Differs(qpu, sp.Qpu)) parts.Add($"先端支持力度 {qpu:N0} → {sp.Qpu:N0} kN/m²");
                    if (Differs(rfu, sp.Rfu)) parts.Add($"周面摩擦力 {rfu:N0} → {sp.Rfu:N0} kN");
                    var after = Springs(sp);
                    if (springs.Length != after.Length || springs.Zip(after).Any(p => Differs(p.First, p.Second))) parts.Add("水平地盤反力");
                    if (parts.Count > 0) changes.Add($"No.{i + 1}: {string.Join("・", parts)}");
                }
            }
            finally
            {
                model.ResumeNotificationsQuiet();
            }
            return changes;
        }

        /// <summary>
        /// 土層-杭セットの今の節点 (保存していた要素分割) に、解析の組み立てが要る節点 (直した地層の境・杭頭部の境) を足して
        /// 並べ直す。地層の境が動いても要素が境をまたがないようにし、利用者が足した分割点は残す。
        /// </summary>
        internal static System.Collections.ObjectModel.ObservableCollection<PileZDataItem> KeepDivisionAndAddLayerBoundaries(SoilPile soilPile, GroundInput ground)
        {
            soilPile.PileBodyInput.PileBodySegmentsUpdate();
            var required = InputModel.SoilPileNodeAltitudes(soilPile.PileBodyInput, ground.GroundLayers, soilPile.Z);

            // 今の節点は属性ごと残す (利用者が足した分割点は「削除できる」(IsChangeable) のまま)。
            // 以前は Z だけを取り出して作り直したので、足した分割点がすべて削除できない固定点になった (2026-10-24 のレビュー)。
            // 解析の組み立てが要る節点 (地層・杭区間・杭頭部の境) は固定点にする。今の節点に無ければ固定点として足す
            var nodes = soilPile.ZDataItems.Where(z => z != null).Select(z =>
            {
                var copy = z.DeepCopy();
                copy.GroundInput = ground;
                if (required.Any(r => InputModel.SameLevel(r, copy.Z))) copy.IsChangeable = false;
                return copy;
            }).ToList();
            foreach (double z in required)
                if (!nodes.Any(n => InputModel.SameLevel(n.Z, z)))
                    nodes.Add(new PileZDataItem { Z = z, GroundInput = ground, IsChangeable = false });

            var merged = new System.Collections.ObjectModel.ObservableCollection<PileZDataItem>();
            foreach (var node in nodes.OrderByDescending(n => n.Z))
            {
                if (merged.Count > 0 && InputModel.SameLevel(merged[^1].Z, node.Z)) continue;
                merged.Add(node);
            }
            return merged;
        }

        private void ApplyPostLoadProtocol(Models.ProjectData? projectData, string? filePath, string successMessage)
        {
            // ObservableCollection 変換（idempotent なので既に ObservableCollection なら維持）
            _fileOperationService.ConvertToObservableCollections(CurrentInputModel);

            // 互換の記録 (既定値で補った・置き換えた・使わなかった項目)。最後にまとめて知らせる
            var compat = new PileDesign.Services.LoadCompatibilityReport(projectData?.FormatVersion ?? 0);
            var notifiedSeparately = new System.Collections.Generic.HashSet<string>();

            // 旧データとの互換性マイグレーション
            if (CurrentInputModel.InputNodes == null) compat.Add(PileDesign.Services.CompatibilityKind.Filled, "一般節点の一覧が無かったので、空の一覧で補いました。");
            if (CurrentInputModel.GridXItems == null) compat.Add(PileDesign.Services.CompatibilityKind.Filled, "通り心 (X) の一覧が無かったので、空の一覧で補いました。");
            if (CurrentInputModel.GridYItems == null) compat.Add(PileDesign.Services.CompatibilityKind.Filled, "通り心 (Y) の一覧が無かったので、空の一覧で補いました。");
            // 水平解析のサマリーは、開いたファイルに保存されていればそれを使う (水平解析のモデルと一緒に保存する)。
            // 以前は保存しておらず、ここで消すだけだったので、開き直すと水平解析の結果があるのに計算書からサマリーが消えた。
            // 前のファイルのサマリーを開いたファイルの計算書に載せないことは変わらない
            DocxOutput.LastAnalysisSummaryText = projectData?.AnaModel != null ? projectData.HorizontalAnalysisSummaryText : null;

            // 解析したときの入力の控え (別の実体のとき)。結果表示・計算書・検定はこちらを読むので、
            // 今の版の形に整える処理は現在の入力と<b>同じものを</b>かける。以前は現在の入力にだけかけていて、
            // 結果を保存した 1.0.35-beta のファイルを開くと、控えの杭はレベル2 の前後判定が補われないまま
            // (既定の「すべて前方杭」) 計算書の表に出ていた。互換の記録は現在の入力の分だけ書く (同じことを二度言わない)
            var loadedSnapshot = projectData?.ResultInputSnapshot is { } loadedSnap && !ReferenceEquals(loadedSnap, CurrentInputModel)
                ? loadedSnap : null;
            if (loadedSnapshot != null)
                _fileOperationService.ConvertToObservableCollections(loadedSnapshot);
            foreach (var model in new[] { CurrentInputModel, loadedSnapshot })
            {
                if (model == null) continue;
                model.InputNodes ??= [];
                // レベル2 の前後判定が無い旧ファイルは、レベル1 の値を写す (それまでレベル1 の判定で解いていたので、結果を変えない)
                foreach (var pile in model.PileLayoutItems ?? [])
                    pile?.FillLevel2FrontFlagsFromLevel1IfMissing();
                model.GridXItems ??= [];
                model.GridYItems ??= [];
                model.EnsureFoundationBeamDefaults();
                model.EnsureAnalysisTargetDefaults();
                // 杭頭部の、杭断面から導く値 (以前は杭頭部ウィンドウを開くまで入らなかった)
                model.SyncPileTopsFromSections();
                // 鋼管杭の杭頭部の検討式の鋼管薄部 EI3 (杭体の区間から配る値。以前のファイルには無い)
                model.SyncSteelPipeHeadThinPipeEI();
            }

            // 許容圧縮と許容せん断の規準は同じもの 1 つになった。別々に選べた時期のファイルは圧縮側に揃える。
            loadedSnapshot?.FundamentalInput?.NormalizeNotification1113();
            if (CurrentInputModel.FundamentalInput?.NormalizeNotification1113() == true)
            {
                compat.Add(PileDesign.Services.CompatibilityKind.Converted, "許容圧縮と許容せん断の規準が食い違っていたので、圧縮側に揃えました (今は 1 つの設定です)。");
                Serilog.Log.Information("[読込] 許容圧縮と許容せん断の規準が食い違っていたので、圧縮側 ({Std}) に揃えました",
                    CurrentInputModel.FundamentalInput.UseNotification1113 ? "告示1113(第8)" : "基礎部材の強度と変形性能");
            }

            // PileZ セマンティクス v1 → v2: pile.Z を「杭頭節点」から「接合節点」へシフト
            // 適用条件: ProjectData.FormatVersion < 2 (旧ファイル) または InputModel 単独ロード (projectData == null)
            if (projectData == null || projectData.FormatVersion < 2)
            {
                CurrentInputModel.MigratePileZSemantics_v1_to_v2();
                // 控えも同じ形式で書かれているので同じ読み替えをする (現在の入力とだけ食い違わないように)
                loadedSnapshot?.MigratePileZSemantics_v1_to_v2();
                compat.Add(PileDesign.Services.CompatibilityKind.Converted, "杭配置の Z を「杭頭の高さ」から「接合節点の高さ」の意味に読み替えました (形式 v1 → v2)。");
            }

            // 地盤の標高を GL からの深さに合わせる (GroundInput.SyncAltitudesFromGLDepths)。食い違ったまま読むと、
            // 杭の地盤ばね・支持力 (標高を読む) と地盤の計算 (GL 深さを読む) が別の地下水位・層で計算される。
            // 解析したときの入力の控えは、その結果を解いたときのまま残す (結果と組の入力を書き換えない)
            var groundAltitudeFixes = SyncGroundAltitudesOnLoad(CurrentInputModel);
            if (groundAltitudeFixes.Count > 0)
            {
                compat.Add(PileDesign.Services.CompatibilityKind.Converted,
                    "地盤の標高が GL からの深さと食い違っていたので、GL からの深さに合わせました (" + string.Join(" / ", groundAltitudeFixes)
                    + ")。杭の地盤ばねと支持力が変わります。解析結果がある場合は、解析をやり直してください。");
                Serilog.Log.Warning("[読込] 地盤の標高を GL からの深さに合わせました: {Fixes}", string.Join(" / ", groundAltitudeFixes));
            }

            // 土層-杭セットの派生値 (支持力度・周面摩擦力・水平地盤反力) を今の計算で導き直す。保存した値が今の計算と違えば知らせる
            var soilPileValueChanges = RefreshSoilPileDerivedValuesOnLoad(CurrentInputModel);
            if (soilPileValueChanges.Count > 0)
            {
                compat.Add(PileDesign.Services.CompatibilityKind.Converted,
                    "土層-杭セットの支持力・地盤ばねを、今の計算で求め直しました (" + string.Join(" / ", soilPileValueChanges.Take(5))
                    + (soilPileValueChanges.Count > 5 ? $" ほか {soilPileValueChanges.Count - 5} 件" : "")
                    + ")。保存されていた値は前の版の計算です。解析結果がある場合は、解析をやり直してください。");
                Serilog.Log.Warning("[読込] 土層-杭セットの派生値を求め直しました: {Changes}", string.Join(" / ", soilPileValueChanges));
            }

            // 単杭沈下の荷重-沈下曲線を土層-杭セットへ戻す。
            // 解析済みの判定 (RestoreAnalysisState) が曲線の有無を見るので、<b>それより前に</b>行う。
            // 旧ファイルはこの節が無く、入力側の "LoadDisplacements" に入っているので、
            // 受け取り口から本体へ移して空にする。
            if (projectData?.SinglePileSettlementResult is { } singlePileCurves)
            {
                singlePileCurves.ApplyTo(CurrentInputModel);
            }
            if (CurrentInputModel?.ElementDivision?.SoilPiles is { } loadedSoilPiles)
            {
                foreach (var sp in loadedSoilPiles) sp?.MigrateLegacyLoadDisplacements();
            }

            // 杭配置番号の同期（PileNo が未設定・重複した旧ファイルに備える）。
            // 旧形式の群杭沈下量は杭ごとに持っていて、下の移行が杭番号で引ける形に移す。
            // 振り直す前に移すと、重なった番号の値を決められず、ずれた番号の杭に別の杭の値が付く。
            _duplicatePileNosOnLoad = DescribeDuplicatePileNos(CurrentInputModel.PileLayoutItems);
            if (_duplicatePileNosOnLoad != null)
            {
                const string duplicated = "重なっていた杭番号を、並び順に振り直しました。";
                compat.Add(PileDesign.Services.CompatibilityKind.Converted, duplicated);
                notifiedSeparately.Add(duplicated);
            }
            UpdatePileLayoutNo();

            // 群杭沈下の結果を入力モデルへ結び付け、旧データの互換マイグレーションを走らせる。
            // 結果は入力とは別の節にある。旧ファイルはこの節が無く、入力側の "CaseRecords"
            // に入っているので、移行がそれを結果側へ移して受け取り口を空にする。
            _legacySettlementNoticesOnLoad = PileDesign.Services.LegacySettlementMigration.AttachResultAndMigrate(
                CurrentInputModel, projectData?.GroupSettlementResult);
            if (_legacySettlementNoticesOnLoad.Count > 0)
            {
                const string legacySettlement = "旧形式の群杭沈下の結果を、今の形 (入力とは別の節) へ移しました。";
                compat.Add(PileDesign.Services.CompatibilityKind.Converted, legacySettlement);
                notifiedSeparately.Add(legacySettlement);
            }

            // 収束状態の記録が無い水平解析の結果 (古い保存ファイル)。以前は収束したものとして検定していた
            if (CurrentModel?.AnalysisStepResults?.Any(r => r?.Status == FEM.StepStatus.Unknown) == true)
                compat.Add(PileDesign.Services.CompatibilityKind.Filled,
                    "水平解析の結果に収束状態の記録がありませんでした (古い保存ファイル)。数値は見られますが、検定は「収束不明」として "
                    + "OK / NG に数えません。判定するには水平解析をやり直してください。");

            // 単杭沈下を杭頭ばねに含めずに解いた、以前の版の群杭沈下解析（基礎梁あり）の結果 (2026-12-06 に解き方を改めた)。
            // 値は以前のまま見られるようにし、再解析が必要と示す (下で沈下の印を立てる。利用者の判断)
            bool legacyBeamAwareOnLoad = PileDesign.Services.LegacySettlementMigration.HasLegacyBeamAwareRecords(CurrentInputModel);
            if (legacyBeamAwareOnLoad)
                compat.Add(PileDesign.Services.CompatibilityKind.Filled, PileDesign.Services.LegacySettlementMigration.LegacyBeamAwareNotice);

            // 梁要素 ComboBox 用の節点候補リストを再構築 (deserialize 直後は空のため)
            CurrentInputModel.RefreshAvailableNodeReferenceOptions();

            OnPropertyChanged(nameof(CurrentInputModel));

            // ViewModel アタッチ・ファイルパス確定
            CurrentInputModel.AttachViewModel(this);
            CurrentFilePath = filePath;

            // ComboBox 用カウントリスト再構築・M-φ キャッシュクリア
            CurrentInputModel.UpdateCountLists();
            // バイリニアコンクリート・オプションを同期し M-φ/NM キャッシュを破棄
            ApplyConcreteModelOptions();
            // 杭頭モデルが杭体から受け取る値 (保存しない) を、合わせ直した Ec で配る (解析の入口と同じ)
            CurrentInputModel.ApplyPileTopModelsFromSections();

            // 地震時軸力モード (絶対 / 変動) を InputModel から復元し、AxialForceModeContext + UI に反映。
            // VL/L1/L2 の値は既にロード済みなので、Context フラグの設定で即時に変動列の表示も切替可能。
            // 各杭の変動軸力コレクションを絶対値ベースで再構築 (deserialize 順序に依存しない安定状態を作る)。
            Common.AxialForceModeContext.IsVariationMode = CurrentInputModel.IsAxialForceVariationMode;
            if (CurrentInputModel.PileLayoutItems != null)
            {
                foreach (var pile in CurrentInputModel.PileLayoutItems)
                    pile.RebuildVariationFromAbsolute();
            }
            RaiseAxialForceModeChanged();   // 分離入力の欄の出し分けも含む

            // 解析結果の復元（projectData=null の場合はフラグのみリセット）
            RestoreAnalysisState(projectData);

            // 水平解析結果を含むファイルをロードした場合、結果テーブル (LatestResultTables) を
            // AnaModel.AnalysisStepResults から再構築する。これがないと「テーブル出力」「グラフ」等の
            // 結果系コマンドの CanExecute が false のまま (ボタンが押せない) になる。
            // (RefreshResultTablesFromLastStep 内で CurrentModel/AnalysisStepResults/HasAnyAnalysisResult を
            //  チェックし、結果が無ければ LatestResultTables=[] にして安全にスキップする)
            RefreshResultTablesFromLastStep();
            RaiseResultCommandsCanExecute();

            // 結果タイプ ComboBox / バッジ用プロパティを再評価
            OnPropertyChanged(nameof(HasGroupSettlementCaseRecords));
            OnPropertyChanged(nameof(IsGroupSettlementActiveCaseBeamAware));
            OnPropertyChanged(nameof(HasGroupSettlementBeamAwareCases));
            OnPropertyChanged(nameof(AvailableActiveLoadingTypes));
            OnPropertyChanged(nameof(SelectedActiveLoadingType));
            OnPropertyChanged(nameof(GroupSettlementRouteOptions));
            OnPropertyChanged(nameof(GroupSettlementRouteSelector));
            // 群杭荷重「基礎梁:有/無」セレクタも基礎梁有無に連動するため再評価
            OnPropertyChanged(nameof(AvailableLoadingTypeOptions));
            OnPropertyChanged(nameof(IsManualRectLoadEditingEnabled));

            // 基礎梁考慮 群杭沈下解析リボンボタン等の CanExecute を再評価
            OpenVerticalBeamCalculationCommand?.NotifyCanExecuteChanged();
            OpenGroupSettlementWithBeamWindowCommand?.NotifyCanExecuteChanged();

            // 荷重ケースの番号を並び順に揃える (理由は NormalizeLoadCaseNumbers)。
            // 解析結果の入力 (スナップショット) が別の実体なら、そちらも揃える。グラフ・計算書はそちらの番号で軸力を引く
            // 杭頭 M–θ のケース別の控えの鍵には番号が入るので、解析したときの入力の振り直す前の番号を控えておき、鍵も移す
            var resultCases = ResultInputModel?.LoadCasesInput is { } rlc
                ? rlc.LoadCasesLevel1.Concat(rlc.LoadCasesLevel2).Where(c => c != null).Select(c => (Case: c, OldNo: c.No)).ToList()
                : [];
            var resultCombinations = ResultInputModel?.LoadCasesInput?.LoadCombinations is { } rcomb
                ? rcomb.Where(c => c != null).Select(c => (Combination: c, OldNo: c.No)).ToList()
                : [];
            var renumbered = CurrentInputModel.LoadCasesInput?.NormalizeLoadCaseNumbers() ?? [];
            if (ResultInputModel != null && !ReferenceEquals(ResultInputModel, CurrentInputModel))
                ResultInputModel.LoadCasesInput?.NormalizeLoadCaseNumbers();
            if (resultCases.Any(c => c.Case.No != c.OldNo) || resultCombinations.Any(c => c.Combination.No != c.OldNo))
            {
                var moves = resultCases.Select(c => (c.Case.Level, c.OldNo, NewNo: c.Case.No)).ToList();
                var combinationMoves = resultCombinations.Select(c => (c.OldNo, NewNo: c.Combination.No)).ToList();
                var springs = (CurrentModel?.RotationalSprings ?? []).AsEnumerable();
                if (CurrentResultSet?.AnaModel is { } resultModel && !ReferenceEquals(resultModel, CurrentModel))
                    springs = springs.Concat(resultModel.RotationalSprings ?? []);
                FEM.RotationalSpring.RenumberCaseKeys(springs, moves, combinationMoves.Count > 0 ? combinationMoves : null);
            }

            // 荷重ケース名の空欄・重複も付け直す (画面の荷重ケースの選択が名前で行われるため。NormalizeLoadCaseNames 参照)
            var renamed = CurrentInputModel.LoadCasesInput?.NormalizeLoadCaseNames() ?? [];
            if (renumbered.Count > 0)
            {
                string text = $"荷重ケースの番号を並び順に振り直しました ({renumbered.Count} 件)。";
                compat.Add(PileDesign.Services.CompatibilityKind.Converted, text);
                notifiedSeparately.Add(text);
            }
            if (renamed.Count > 0)
            {
                string text = $"荷重ケース名の空欄・重複を付け直しました ({renamed.Count} 件)。";
                compat.Add(PileDesign.Services.CompatibilityKind.Converted, text);
                notifiedSeparately.Add(text);
            }
            if (ResultInputModel != null && !ReferenceEquals(ResultInputModel, CurrentInputModel))
                ResultInputModel.LoadCasesInput?.NormalizeLoadCaseNames();

            // Undo 履歴をクリアして読込状態を初期状態として保存
            // SaveUndoState は全編集の集約点なので、解析後に編集した記録も立ってしまう。
            // ファイルから復元した値を控えておき、あとで戻す。
            bool changedSinceAnalysisOnLoad = InputChangedSinceAnalysis;
            // 沈下の記録も同じく控えて戻す。以前は水平解析の印だけを戻していたので、沈下の結果を持つファイルを
            // 開いただけで「沈下解析の結果は入力変更前のもの」と出て、変更した項目に読込の処理の名前まで並んでいた
            // 沈下系は解析ごとに持つ (どれが古いか)
            var settlementStaleOnLoad = _staleSettlementAnalyses;
            // 番号を振り直したら、読み込んだ解析結果は別のケースの軸力で解いた恐れがある。再解析を促す
            if (renumbered.Count > 0 && CurrentModel != null)
                changedSinceAnalysisOnLoad = true;
            // 地盤の標高を直したら、読み込んだ結果は直す前の地盤で解いている。再解析を促す
            if (groundAltitudeFixes.Count > 0 || soilPileValueChanges.Count > 0)
            {
                if (CurrentModel != null) changedSinceAnalysisOnLoad = true;
                foreach (var kind in EachSettlementAnalysis)
                    if (HasSettlementResultOf(kind)) settlementStaleOnLoad |= kind;
            }
            // 以前の版の解き方の群杭沈下（基礎梁あり）の結果は、入力が同じでも今の解き方の結果ではない。
            // 解析したときの入力の署名を取らない (印が立っている) ので、元に戻す・やり直しでも印は降りない
            if (legacyBeamAwareOnLoad) settlementStaleOnLoad |= SettlementAnalyses.GroupWithBeam;
            _undoManager.Clear();
            SaveUndoState();

            // 読み込んだ直後は保存していない作業は無い。
            // (直前の SaveUndoState で編集扱いになるため、その後に戻す)
            MarkProjectReplaced();
            RestoreInputChangedSinceAnalysis(changedSinceAnalysisOnLoad);
            RestoreSettlementStale(settlementStaleOnLoad);
            // 元に戻したときに比べる相手 (解析したときの入力の署名)。荷重ケースの番号・名前を揃えたあとに取る
            CaptureInputSignaturesAfterLoad();

            // 最終描画＆通知
            UpdateWindowImmediate();
            ShowToast(successMessage);

            // 既製コンクリート杭ライブラリの整合性チェック (デフォルト径 1200mm にフォールバックして
            // 描画・解析が意図せず狂うのを防ぐため、ロード後に一括で検証して警告する)
            ShowPrecastPileNameWarningsIfAny(CurrentInputModel);

            if (renamed.Count > 0)
            {
                Serilog.Log.Information("[読込] 荷重ケース名を付け直しました: {Changes}", string.Join(" / ", renamed));
                MessageService.Show(DescribeRenamedLoadCases(renamed), "荷重ケース名", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            // 杭と FEM 要素の対応表を張り直せなかったもの (結果が一部欠けて表示される)
            if (_pileFemLinkProblemsOnLoad.Count > 0)
            {
                Serilog.Log.Warning("[読込] 杭と解析結果の対応を張り直せませんでした: {Problems}", string.Join(" / ", _pileFemLinkProblemsOnLoad));
                MessageService.Show(Models.PileFemLinkTable.DescribeProblems(_pileFemLinkProblemsOnLoad),
                    "解析結果の読込", MessageBoxButton.OK, MessageBoxImage.Warning);
                _pileFemLinkProblemsOnLoad = [];
            }

            // 杭番号の重なり (並び順に振り直した)。杭番号で引く保存済みの結果は、別の杭の値になっている恐れがある
            if (_duplicatePileNosOnLoad != null)
            {
                Serilog.Log.Warning("[読込] 杭番号が重なっていたので並び順に振り直しました: {Duplicates}", _duplicatePileNosOnLoad);
                MessageService.Show(_duplicatePileNosOnLoad, "杭番号", MessageBoxButton.OK, MessageBoxImage.Warning);
                _duplicatePileNosOnLoad = null;
            }

            // 旧形式の群杭沈下の結果を移したときの知らせ (収束状態が不明・移せなかった杭)
            if (_legacySettlementNoticesOnLoad.Count > 0)
            {
                Serilog.Log.Warning("[読込] 旧形式の群杭沈下の結果: {Notices}", string.Join(" / ", _legacySettlementNoticesOnLoad));
                MessageService.Show(string.Join("\n\n", _legacySettlementNoticesOnLoad),
                    "群杭沈下の結果の読込", MessageBoxButton.OK, MessageBoxImage.Warning);
                _legacySettlementNoticesOnLoad = [];
            }

            // 荷重組合せの表示名の重なり (画面の選択で見分けられない)。表示名は係数から決まり付け直せないので知らせるだけ
            var duplicateCombinations = CurrentInputModel.LoadCasesInput?.DescribeDuplicateCombinationNames() ?? [];
            if (duplicateCombinations.Count > 0)
            {
                Serilog.Log.Warning("[読込] 荷重組合せの表示名が重なっています: {Duplicates}", string.Join(" / ", duplicateCombinations));
                MessageService.Show(DescribeDuplicateCombinationNames(duplicateCombinations), "荷重組合せ", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            if (renumbered.Count > 0)
            {
                Serilog.Log.Warning("[読込] 荷重ケースの番号を並び順に振り直しました: {Changes}", string.Join(" / ", renumbered));
                MessageService.Show(DescribeRenumberedLoadCases(renumbered, hasResults: CurrentModel != null),
                    "荷重ケースの番号", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            // 今の版で読み込みに使わなかった項目 (保存し直すと消える)
            if (projectData != null)
            {
                var (unused, missing) = _fileOperationService.CompareInputProperties(projectData, CurrentInputModel);
                foreach (var name in unused)
                    compat.Add(PileDesign.Services.CompatibilityKind.Unused, $"「{name}」(今の版では使っていない項目です)");
                // ファイルに無かった項目は、作ったときの既定値で埋まっている (null の一覧を補ったものは上で記録済み)
                foreach (var name in missing)
                    compat.Add(PileDesign.Services.CompatibilityKind.Filled, $"「{name}」(ファイルに無かったので既定値にしました)");
            }
            ShowLoadCompatibilityIfAny(compat, notifiedSeparately);

            // 杭配置・土層-杭セット・杭体・地盤のあいだの番号の参照。グラフ・計算書を開いたときに初めて落ちる前に知らせる
            ShowReferenceProblemsIfAny();
        }

        /// <summary>直近に開いたファイルの互換の記録 (入力の診断の一覧に「情報」として出す)。</summary>
        internal PileDesign.Services.LoadCompatibilityReport? LastLoadCompatibility { get; private set; }

        /// <summary>
        /// 互換の記録を残し、個別のダイアログで知らせていないもの (古い形式・既定値の補完・使わなかった項目) があれば
        /// まとめて知らせる。保存し直す前に確かめられるように。
        /// </summary>
        internal void ShowLoadCompatibilityIfAny(PileDesign.Services.LoadCompatibilityReport compat, System.Collections.Generic.ISet<string> notifiedSeparately)
        {
            LastLoadCompatibility = compat.IsEmpty ? null : compat;
            foreach (var e in compat.Entries) Serilog.Log.Information("[読込] 互換 ({Kind}): {Text}", e.Kind, e.Text);
            if (compat.NeedsNotice(notifiedSeparately) && compat.Describe() is { } text)
                MessageService.Show(text, "古い形式からの読み込み", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>
        /// 番号の参照の食い違いを知らせ、関係する杭を選ぶ。直し方 (選び直す / 要素分割をやり直す) を分けて書く。
        /// データは書き換えない。問題が無ければ何もしない。
        /// </summary>
        internal PileDesign.Services.ReferenceIntegrityReport ShowReferenceProblemsIfAny()
        {
            var report = PileDesign.Services.ReferenceIntegrity.Check(CurrentInputModel);
            if (report.Describe() is not { } text) return report;
            foreach (var d in report.All) Serilog.Log.Warning("[読込] 番号の参照: {Diagnostic}", d.ToLogLine());
            var selection = PileDesign.Services.DiagnosticSelection.Resolve(report.All, CurrentInputModel);
            SelectForReview(selection);
            if (PileDesign.Services.DiagnosticSelection.DescribeSelection(selection) is { } scope) text += "\n\n" + scope;
            MessageService.Show(text, "入力の番号の参照", MessageBoxButton.OK, MessageBoxImage.Warning);
            return report;
        }

        /// <summary>荷重ケース名を付け直したことを知らせる文面。</summary>
        internal static string DescribeRenamedLoadCases(IReadOnlyList<string> renamed)
            => "荷重ケース名が空欄または重複していたので、重ならない名前を付けました。\n"
               + "グラフ・表・計算書で荷重ケースを見分けるのに使うためです (名前は荷重ケースのウィンドウで変更できます)。\n\n"
               + string.Join("\n", renamed.Take(10))
               + (renamed.Count > 10 ? $"\n…ほか {renamed.Count - 10} 件" : "");

        /// <summary>荷重組合せの表示名が重なっていることを知らせる文面。</summary>
        internal static string DescribeDuplicateCombinationNames(IReadOnlyList<string> duplicates)
            => "次の荷重組合せは、係数を小数 2 桁に丸めた表示名が同じです。\n\n"
               + string.Join("\n", duplicates.Take(10))
               + (duplicates.Count > 10 ? $"\n…ほか {duplicates.Count - 10} 件" : "")
               + "\n\nグラフ・表・メイン画面の荷重組合せの選択では見分けられず、番号の小さい組合せが選ばれます。"
               + "解析・検定・計算書は組合せを番号で区別しているので、結果には影響しません。"
               + "見分けて表示するには、荷重ケースのウィンドウで荷重組合せを作り直してください。";

        /// <summary>荷重ケースの番号を振り直したことを知らせる文面。</summary>
        internal static string DescribeRenumberedLoadCases(IReadOnlyList<string> renumbered, bool hasResults)
            => "荷重ケース (または荷重組合せ) の番号が一覧の並び順と合っていなかった (重複・欠番・順序の入れ替わり) ので、並び順に振り直しました。\n"
               + "杭の地震時軸力は荷重ケースの並び順で対応させています。番号がずれたままだと、解析が別のケースの軸力を使います。\n\n"
               + string.Join("\n", renumbered.Take(10))
               + (renumbered.Count > 10 ? $"\n…ほか {renumbered.Count - 10} 件" : "")
               + (hasResults
                   ? "\n\nこのファイルの解析結果は、振り直す前の番号で解いた恐れがあります。再解析してください。"
                   : "");

        /// <summary>
        /// 全 PileSection の SelectedPrecastPile.Name がライブラリに存在するかチェックし、
        /// 不一致があれば箇所のリストを返す。副作用なし。
        /// </summary>
        private static List<string> ValidatePrecastPileNames(InputModel model)
        {
            var issues = new List<string>();
            if (model?.PileBodies == null) return issues;

            for (int i = 0; i < model.PileBodies.Count; i++)
            {
                var pb = model.PileBodies[i];
                if (pb?.PileBodyType != PileTypeNames.PrecastConcrete) continue; // 既製のみ対象
                if (pb.PileBodySegments == null) continue;

                for (int j = 0; j < pb.PileBodySegments.Count; j++)
                {
                    var seg = pb.PileBodySegments[j];
                    var sec = seg?.PileSection;
                    if (sec == null) continue;

                    if (!sec.IsSelectedPrecastPileInLibrary())
                    {
                        var name = sec.SelectedPrecastPile?.Name ?? "(empty)";
                        var refLabel = string.IsNullOrEmpty(pb.PileBodyRef) ? "" : $" {pb.PileBodyRef}";
                        issues.Add($"杭体 No.{i + 1}{refLabel} 区間 No.{j + 1}: 「{name}」が {sec.PileSectionType} ライブラリに存在しません。");
                    }
                }
            }
            return issues;
        }

        /// <summary>
        /// ValidatePrecastPileNames の結果を MessageBox で表示する。問題がなければ何もしない。
        /// </summary>
        private static void ShowPrecastPileNameWarningsIfAny(InputModel model)
        {
            var issues = ValidatePrecastPileNames(model);
            if (issues.Count == 0) return;

            string body =
                "次の杭断面名が既製杭ライブラリに存在しません。\n" +
                "これらの杭は杭径が既定値 (1,200 mm) のままになるため、図と検定の値が実際の杭と異なります。\n" +
                "杭体ウィンドウで杭断面を選び直してください。\n\n" +
                string.Join("\n", issues);

            PileDesign.Services.MessageService.Show(
                body,
                "杭断面名の不一致",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Warning);
        }

        // InputModel 単体ロード（ProjectData ラッパーでない旧形式ファイル用フォールバック）
        public bool TryLoadInputModelFileUsingInputModelLoader(string filePath)
        {
            try
            {
                var loaded = InputModel.LoadFromFile(filePath, this);
                if (loaded == null)
                {
                    MessageService.Show($"ファイルの読込に失敗しました。\n{filePath}", "読込エラー", MessageBoxButton.OK, MessageBoxImage.Error);
                    return false;
                }

                CurrentInputModel = loaded;
                // InputModel 単体ロードには解析結果が含まれないため projectData=null で渡す。
                // CurrentModel と解析フラグは RestoreAnalysisState 内でリセットされる。
                ApplyPostLoadProtocol(projectData: null, filePath: filePath, successMessage: "読込が完了しました。");
                return true;
            }
            catch (Exception ex)
            {
                MessageService.ShowError($"ファイル読込中にエラーが発生しました。", ex, "読込エラー");
                return false;
            }
        }

        // 「確認なしでファイルを開く」コマンドは置かない (どこからも辿れなかったので 2026-09-19 に撤去)。
        // 読込は OpenInputModelFile を通す (未保存の作業の確認と読込後の後処理が要る)。

        [RelayCommand]
        public async Task OpenInputModelFile()
        {
            var openFileDialog = new OpenFileDialog
            {
                Filter = "PileDesign プロジェクト (*.pdj;*.json)|*.pdj;*.json|PileDesign プロジェクト (*.pdj)|*.pdj|JSON Files (*.json)|*.json",
                DefaultExt = "pdj"
            };

            if (openFileDialog.ShowDialog() != true)
                return;

            // 開く前に、保存していない作業の扱いを確認する
            if (!await ConfirmDiscardUnsavedWorkAsync())
                return;

            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                StatusMessage = "読込中...";
                var projectData = await _fileOperationService.LoadProjectDataAsync(openFileDialog.FileName);

                if (projectData?.InputModel != null)
                {
                    ApplyLoadedProjectData(projectData, openFileDialog.FileName, "読込が完了しました。");
                }
                else
                {
                    // ProjectData の体裁でない (InputModel が無い) 場合を想定して
                    // InputModel 単体で読めるか試す
                    var ok = TryLoadInputModelFileUsingInputModelLoader(openFileDialog.FileName);
                    if (!ok)
                        throw new InvalidOperationException("ファイル形式が不正です。ProjectData でも InputModel でもありません。");
                    return;
                }

                // MRU に追加
                _mruService.AddFile(CurrentFilePath);

                // 自動保存を開始 (自動保存は常に入力のみ = 軽量。結果は含めない)
                _autoSaveService.Start(CurrentFilePath, CurrentInputModel, null, null);
            }
            catch (Exception ex)
            {
                HandleFileLoadError(ex, openFileDialog.FileName);
            }
            finally
            {
                StatusMessage = "準備完了";
                Mouse.OverrideCursor = null;
            }
        }

        /// <summary>
        /// ファイル読込時に解析結果の状態を復元する
        /// </summary>
        // internal はテスト用 (ElementSplitRestoreTests)
        internal void RestoreAnalysisState(Models.ProjectData? projectData)
        {
            // まずすべてリセット
            IsElementSplit = false;
            IsHorizontalAnalysisDone = false;
            IsVerticalAnalysisDone = false;
            IsGroupPileSettlementAnalysisDone = false;
            IsVerticalBeamAnalysisDone = false;
            VerticalBeamCaseResults = null;

            // projectData が null（InputModel 単体ロード）の場合は
            // リセットのみで完了。CurrentModel の以前の値を消すために null を代入する。
            if (projectData == null)
            {
                CurrentModel = null;
                return;
            }

            var anaModel = CurrentModel;
            var soilPiles = CurrentInputModel?.ElementDivision?.SoilPiles;

            // 杭要素分割済みかどうかは保存値を優先する。
            // AnaModel の有無から推定すると、解析結果を保持したまま分割だけ取り消した状態が
            // 復元できない (開き直すと分割済みに戻り、メイン画面の杭が「分割後」の色になる)。
            if (projectData.IsElementSplit.HasValue)
            {
                IsElementSplit = projectData.IsElementSplit.Value;
            }
            else if (anaModel?.Nodes != null && anaModel.Nodes.Count > 0)
            {
                // 旧ファイル: 保存値が無いので従来どおり推定する
                IsElementSplit = true;
            }

            // 水平解析済み判定: AnalysisStepResultsが存在する
            if (anaModel?.AnalysisStepResults != null && anaModel.AnalysisStepResults.Count > 0)
            {
                IsHorizontalAnalysisDone = true;
            }

            // 単杭沈下解析済み判定: SoilPilesにLoadDisplacementsが存在する
            if (soilPiles != null && soilPiles.Count > 0)
            {
                bool anyHasLoadDisp = false;
                foreach (var sp in soilPiles)
                {
                    if (sp.LoadDisplacements != null && sp.LoadDisplacements.Count > 0)
                    {
                        anyHasLoadDisp = true;
                        break;
                    }
                }
                if (anyHasLoadDisp)
                    IsVerticalAnalysisDone = true;
            }

            // 群杭沈下解析済み判定: ケースの結果があるか。
            // 複製しか持たない旧ファイルも、この時点では
            // MigrateCaseRecordLoadingType が記録を建て終えている。
            var settlement = CurrentInputModel?.PileGroupSettlement;
            if (settlement != null && (settlement.CaseRecords?.Count ?? 0) > 0)
            {
                IsGroupPileSettlementAnalysisDone = true;
            }

            // 基礎梁鉛直解析結果の復元
            if (projectData.VerticalBeamCaseResults != null && projectData.VerticalBeamCaseResults.Count > 0)
            {
                VerticalBeamCaseResults = new ObservableCollection<FEM.VerticalBeamCaseResult>(projectData.VerticalBeamCaseResults);
                IsVerticalBeamAnalysisDone = true;
            }

            RestoreAnalysisResultSet(projectData);
        }

        /// <summary>
        /// 解析結果セット（結果 + 解析時の入力）をファイルから復元する。
        ///
        /// 保存側は現在の入力とは別に「解析を実行した時点の入力」を持たせている。
        /// これを復元しないと、編集途中で保存したファイルを開き直したときに
        /// 結果が現在の入力を基準に描かれ、混在表示に戻ってしまう。
        /// 旧ファイル（スナップショットなし）は現在の入力で代用する（従来と同じ挙動）。
        /// </summary>
        /// <summary>直近の読込で、杭と FEM 要素の対応表を張り直せなかったもの (読込の仕上げで知らせて空にする)。</summary>
        private IReadOnlyList<string> _pileFemLinkProblemsOnLoad = [];

        /// <summary>直近の読込で、旧形式の群杭沈下の結果を移したときの知らせ (読込の仕上げで知らせて空にする)。</summary>
        private IReadOnlyList<string> _legacySettlementNoticesOnLoad = [];

        /// <summary>直近の読込で、杭番号が重なっていたときの知らせ (無ければ null)。</summary>
        private string? _duplicatePileNosOnLoad;

        /// <summary>
        /// 杭番号が重なっていれば、振り直すことを知らせる文面 (重なりが無ければ null)。
        /// 手で直したファイルなどで起きる。読込では杭番号を並び順に振り直すので、杭番号で引く保存済みの結果
        /// (群杭沈下の杭ごとの沈下量など) は別の杭の値になっている恐れがある。
        /// </summary>
        internal static string? DescribeDuplicatePileNos(IEnumerable<Models.InputData.PileLayoutDataItem>? piles)
        {
            var duplicates = (piles ?? []).Where(p => p != null).GroupBy(p => p.PileNo)
                .Where(g => g.Count() > 1).OrderBy(g => g.Key)
                .Select(g => $"No.{g.Key} ({g.Count()} 本)").ToList();
            if (duplicates.Count == 0) return null;
            return "同じ杭番号が複数の杭に付いていたので、杭番号を並び順に振り直しました: "
                 + string.Join("・", duplicates) + "。\n"
                 + "杭番号で対応付けて保存されていた結果 (群杭沈下の杭ごとの沈下量など) は、別の杭の値になっている恐れがあります。"
                 + "解析をやり直してください。";
        }

        private void RestoreAnalysisResultSet(Models.ProjectData projectData)
        {
            bool hasResults = IsHorizontalAnalysisDone || IsVerticalAnalysisDone
                              || IsGroupPileSettlementAnalysisDone || IsVerticalBeamAnalysisDone;
            if (!hasResults && projectData.AnaModel == null)
            {
                SetRestoredResultSet(null, changedSinceAnalysis: false);
                return;
            }

            var snapshot = projectData.ResultInputSnapshot;
            bool snapshotIsSeparate = snapshot != null && !ReferenceEquals(snapshot, CurrentInputModel);

            if (snapshot == null)
            {
                // 旧ファイル / スナップショット無し: 現在の入力が解析時の入力でもある
                snapshot = CurrentInputModel;
            }
            else if (snapshotIsSeparate)
            {
                // スナップショット側もデシリアライズ直後なので、現在の入力と同じ整備をしておく
                _fileOperationService.ConvertToObservableCollections(snapshot);
                snapshot.RefreshAvailableNodeReferenceOptions();
                snapshot.AttachViewModel(this);
                snapshot.UpdateCountLists();

                // 杭断面の Ec は読込の時点の (前の作業の) 材料モデル化オプションで導かれている。
                // 控えは控え自身の基本設定で求め直す (今の入力は ApplyConcreteModelOptions が合わせる。控えには届かない)
                snapshot.RecalculateConcreteEWithOwnOptions();
                // 杭頭モデルが杭体から受け取る値 (保存しない) を、求め直した Ec で配る (解析の入口と同じ)
                snapshot.ApplyPileTopModelsFromSections();

                // 単杭沈下の曲線は入力の節に書き出さないので、スナップショットの
                // 土層-杭セットには入っていない。結果表示はスナップショットを読むため写す。
                Models.Results.SinglePileSettlementResult.CopyCurves(CurrentInputModel, snapshot);

                // 群杭沈下の結果は 1 つしかない。スナップショットからも同じインスタンスを指させる。
                // 別々に持つと、結果表示 (スナップショットを読む) と入力系の表示がずれる。
                if (CurrentInputModel?.PileGroupSettlement != null)
                {
                    snapshot.PileGroupSettlement ??= new PileGroupSettlement();
                    snapshot.PileGroupSettlement.Result = CurrentInputModel.PileGroupSettlement.Result;
                }
            }

            // AnaModel.InputModel は getter のみで JSON から復元されないため張り直す
            projectData.AnaModel?.RebindInputModel(snapshot);

            // 杭 → FEM 要素の関連も [JsonIgnore] で落ちるので、保存した対応表から張り直す。
            // これが無いと杭ごとに結果を引く表示 (M-φ グラフ・限界線など) が空になる。
            // 張り直せなかったものは読込の仕上げで知らせる (ApplyPostLoadProtocol)
            _pileFemLinkProblemsOnLoad = Models.PileFemLinkTable.Apply(projectData.PileFemLinks, snapshot, projectData.AnaModel);

            var set = new Models.AnalysisResultSet
            {
                InputSnapshot = snapshot,
                AnaModel = projectData.AnaModel,
                VerticalBeamCaseResults = projectData.VerticalBeamCaseResults,
                CapturedAt = projectData.ResultCapturedAt ?? DateTime.Now,
                RunRecords = [.. (projectData.AnalysisRunRecords ?? []).Where(r => r != null)],
                HasHorizontal = IsHorizontalAnalysisDone,
                HasVertical = IsVerticalAnalysisDone,
                HasGroupPileSettlement = IsGroupPileSettlementAnalysisDone,
                HasVerticalBeam = IsVerticalBeamAnalysisDone,
                IsElementSplit = IsElementSplit,
            };

            // 保存された値をそのまま使う。旧ファイルには無いので、その場合だけ
            // 従来の判定 (スナップショットが別インスタンスか) に落とす。
            // この判定は「常に true」になる誤りだったが、旧ファイルでは
            // 編集済みを見落とすより出しすぎる側に倒しておく。
            // 沈下系の解析ごとの陳腐化は、記録のあるファイル (2026-10-11 以降) ならそれを使う。
            // 旧ファイルは「解析後に編集した」だけなので、編集済みなら沈下系はすべて古いとする (以前と同じ扱い)
            SetRestoredResultSet(set,
                changedSinceAnalysis: projectData.InputChangedSinceAnalysis ?? snapshotIsSeparate,
                staleSettlement: projectData.StaleSettlementResults is { } staleKeys
                    ? ParseSettlementAnalysisKeys(staleKeys) : null);
        }

        // docx 出力設定（Include* フラグ・一括選択/解除・出力前検証）は
        // MainWindowViewModel.DocxOutput.cs に分離した。

        // Word ファイルに保存するメソッド
        // 出力前チェック（未選択の確認）は OK ボタン（DocxOutputWindow.OkButton_Click）で行う。
        // コマンドとしては使っていない (計算書出力ウィンドウの code-behind から直接呼ぶ)。2026-09-19 に属性を外した。
        // 結末を返す。出力設定の画面はそれを見て閉じるかどうかを決める (ShouldCloseReportOptions)。
        public ReportOutputResult OutputWordFile()
        {
            // ファイル名: (yyMMdd)_(HHmm)_構造計算書_(本体ファイル名).docx
            // 本体ファイル名がない (未保存) 場合は「Untitled」をフォールバック。
            string projectBaseName = !string.IsNullOrEmpty(CurrentFilePath)
                ? System.IO.Path.GetFileNameWithoutExtension(CurrentFilePath)
                : "Untitled";
            string defaultDocxName = $"{DateTime.Now:yyMMdd_HHmm}_構造計算書_{projectBaseName}.docx";

            Microsoft.Win32.SaveFileDialog saveFileDialog = new()
            {
                Filter = "Word documents (*.docx)|*.docx|All files (*.*)|*.*",
                FileName = defaultDocxName
            };

            // 解析したときの入力の控えが無いまま入力を編集した。計算書は編集後の入力と解析結果を混ぜることになり、
            // 解析時の入力で作り直す手段も無いので出さない
            if (ResultsMixedWithEditedInput)
            {
                MessageService.Show(
                    "解析結果の控え（解析したときの入力の写し）が無いまま入力が編集されたため、" +
                    "解析結果と整合する計算書を作れません。\n\n再解析してから出力してください。",
                    "計算書", MessageBoxButton.OK, MessageBoxImage.Warning);
                return ReportOutputResult.Refused;
            }

            // 作る前の確認 (MainWindowViewModel.ReportPreflight.cs): 未実施の解析・入力変更前の結果・NG・判定できない項目を
            // まとめて見せ、確認先へ移れるようにする。計算書は「解析を実行した時点の入力」で作る (結果と整合するのはそれだけ)
            // ことも、入力を編集していればここで断る。確かめることが無ければ画面は出さない
            var preflight = ConfirmReportPreflight();
            if (preflight == ReportPreflightChoice.Navigate) return ReportOutputResult.Navigated;
            if (preflight != ReportPreflightChoice.Proceed) return ReportOutputResult.Cancelled;

            Serilog.Log.Information("[Docx] 保存ダイアログ表示");
            if (saveFileDialog.ShowDialog() == true)
            {
                bool created = false;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    StatusMessage = "計算書作成中... (大規模モデルでは数十秒〜数分かかる場合があります)";
                    Serilog.Log.Information("[Docx] 開始: {File}", System.IO.Path.GetFileName(saveFileDialog.FileName));

                    // CurrentModel は CaptureAnalysisResultSet で既にスナップショット側を指している。
                    // 入力もそちらに合わせないと「変位は解析時・断面は編集後」の計算書になる。
                    var inputForReport = ResultInputModel;
                    // 計算書に載せるケースの選択は、計算書出力ウィンドウで今の入力に対して行っている。解析時の入力へ写す
                    inputForReport?.LoadCasesInput?.CopyReportSelectionFrom(CurrentInputModel?.LoadCasesInput);
                    var doc = new Output.WordDocument(inputForReport, CurrentModel, this);
                    // 材料モデルのオプション (プロセス共有) は、作っている間だけ解析したときの入力のものにする。
                    // 以前は今の基本設定のまま作っていたので、解析のあとに設定を変えると、本文は「本計算に適用したもの」と
                    // 書きながら、材料モデル化の表と N-M などの限界値が変更後の設定で出た
                    bool completed;
                    SyncStaticOptionsFor(inputForReport ?? CurrentInputModel);
                    try
                    {
                        // 進み具合と「中止」の窓を出して作る。止めたときは作りかけを残さない (前に出力した計算書はそのまま)
                        completed = RunCancellableReport(run => doc.CreateWordDocument(inputForReport, saveFileDialog.FileName, run));
                    }
                    finally
                    {
                        SyncStaticOptionsFor(CurrentInputModel);
                    }
                    if (!completed)
                    {
                        sw.Stop();
                        Serilog.Log.Information("[Docx] 中止 ({Elapsed:N1}秒経過時点)", sw.Elapsed.TotalSeconds);
                        ShowToast("計算書の作成を中止しました。ファイルは作成・変更していません。");
                        return ReportOutputResult.Cancelled;
                    }

                    created = true;
                    sw.Stop();
                    Serilog.Log.Information("[Docx] 完了: {Elapsed:N1} 秒, ファイル: {File}",
                        sw.Elapsed.TotalSeconds, System.IO.Path.GetFileName(saveFileDialog.FileName));

                    ShowToast($"計算書を作成しました ({sw.Elapsed.TotalSeconds:N1}秒)"
                              + (doc.TexFilePath != null ? "。数式の .tex も出力しました" : ""));

                    // 作成できずに省いた図・表があれば知らせる (計算書の該当位置にも赤字で注記が入っている)
                    if (doc.OmittedItems.Count > 0)
                        MessageService.Show(DescribeOmittedReportItems(doc.OmittedItems),
                            "計算書の作成 (一部を省きました)", MessageBoxButton.OK, MessageBoxImage.Warning);
                    // 省いてはいないが読み手に知らせること (表紙の図を載せなかった・数値でない値を含む表)
                    if (doc.Warnings.Count > 0)
                        MessageService.Show("計算書は作成しましたが、次の点を確認してください。\n\n"
                            + string.Join("\n\n", doc.Warnings.Select(w => "・" + w)),
                            "計算書の作成 (確認してください)", MessageBoxButton.OK, MessageBoxImage.Warning);

                    // 「目次を F9 で更新」は出力後に必ず要る手順なので、
                    // 数秒で消える Toast だけに載せず、ステータスバーにも残す。
                    StatusMessage = $"計算書を作成しました: {saveFileDialog.FileName}"
                                  + (doc.TexFilePath != null ? $"（数式: {System.IO.Path.GetFileName(doc.TexFilePath)}）" : "")
                                  + "　／　Word で開き、目次の上をクリック → F9 でフィールドを更新してください";

                }
                catch (Exception ex)
                {
                    sw.Stop();
                    Serilog.Log.Warning(ex, "[Docx] 失敗 ({Elapsed:N1}秒経過時点)", sw.Elapsed.TotalSeconds);
                    MessageService.ShowSaveFailed("計算書 (Word)", ex);
                    return ReportOutputResult.Failed;
                }
                finally
                {
                    // 作成できたときは、上で出した保存先と F9 の案内を残す (以前はここで無条件に消していた)
                    if (!created) StatusMessage = "準備完了";
                }

                // 作成したdocxファイルを自動的に開く。作成とは別に扱う (2026-10-18 のレビュー)。
                // 以前は作成と同じ try の中にあり、関連付けが無いなどで開けないと、作成済みなのに「保存失敗」と出た
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = saveFileDialog.FileName,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "[Docx] 作成した計算書を自動で開けませんでした: {File}", saveFileDialog.FileName);
                    MessageService.Show(DescribeReportOpenFailed(saveFileDialog.FileName),
                        "計算書の作成 (自動で開けませんでした)", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return ReportOutputResult.Completed;
            }
            return ReportOutputResult.Cancelled;
        }

        /// <summary>作成した計算書を自動で開けなかったときの知らせ。作成はできているので、保存先を示す。</summary>
        internal static string DescribeReportOpenFailed(string path) =>
            "計算書は作成済みですが、自動で開けませんでした。\n\n"
            + $"保存先: {path}\n\n"
            + "エクスプローラーでこのファイルを開いてください (.docx を開くアプリが設定されていない可能性があります)。";


        // Rhino 3D (.3dm) ファイルにエクスポートするメソッド
        [RelayCommand]
        public void Export3dmFile()
        {
            Microsoft.Win32.SaveFileDialog saveFileDialog = new()
            {
                Filter = "Rhino 3D (*.3dm)|*.3dm|All files (*.*)|*.*",
                DefaultExt = ".3dm",
                FileName = "PileModel_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".3dm"
            };

            if (saveFileDialog.ShowDialog() == true)
            {
                try
                {
                    var exporter = new Output.Rhino3dmExporter(CurrentInputModel);
                    exporter.Export(saveFileDialog.FileName);
                    ShowToast($"3dm ファイルを作成しました");
                    // 出力先は後から参照したくなるのでステータスバーにも残す
                    StatusMessage = $"3dm ファイルを作成しました: {saveFileDialog.FileName}";
                }
                catch (Exception ex)
                {
                    MessageService.ShowSaveFailed("3dm", ex);
                }
            }
        }

        // DXF ファイルにエクスポートするメソッド
        [RelayCommand]
        public void ExportDxfFile()
        {
            Microsoft.Win32.SaveFileDialog saveFileDialog = new()
            {
                Filter = "DXF (*.dxf)|*.dxf|All files (*.*)|*.*",
                DefaultExt = ".dxf",
                FileName = "PileModel_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".dxf"
            };

            if (saveFileDialog.ShowDialog() == true)
            {
                try
                {
                    var exporter = new Output.DxfExporter(CurrentInputModel);
                    exporter.Export(saveFileDialog.FileName);
                    ShowToast($"DXF ファイルを作成しました");
                    // 出力先は後から参照したくなるのでステータスバーにも残す
                    StatusMessage = $"DXF ファイルを作成しました: {saveFileDialog.FileName}";
                }
                catch (Exception ex)
                {
                    MessageService.ShowSaveFailed("DXF", ex);
                }
            }
        }

        [RelayCommand]
        public void ExportDxfPlanFile()
        {
            Microsoft.Win32.SaveFileDialog saveFileDialog = new()
            {
                Filter = "DXF (*.dxf)|*.dxf|All files (*.*)|*.*",
                DefaultExt = ".dxf",
                FileName = "PilePlan_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".dxf"
            };

            if (saveFileDialog.ShowDialog() == true)
            {
                try
                {
                    var exporter = new Output.DxfPlanExporter(CurrentInputModel);
                    exporter.Export(saveFileDialog.FileName);
                    ShowToast($"伏図 DXF ファイルを作成しました");
                    // 出力先は後から参照したくなるのでステータスバーにも残す
                    StatusMessage = $"伏図 DXF ファイルを作成しました: {saveFileDialog.FileName}";
                }
                catch (Exception ex)
                {
                    MessageService.ShowSaveFailed("伏図の DXF", ex);
                }
            }
        }

        /// <summary>
        /// midas Gen MGT ファイルにエクスポートする。
        ///
        /// 出力するモデルは<b>現在の入力から組み直す</b>。
        /// <see cref="CurrentModel"/> は解析を実行した時点のスナップショットなので、
        /// そのまま出すと入力を編集したあとに画面と違う形状が出てしまう。
        /// 前提は「水平解析が実行済み」ではなく「杭要素分割が実行済み」
        /// （分割が無いと FEM モデルを組めない）。
        /// </summary>
        [RelayCommand]
        public void ExportMgtFile()
        {
            var soilPiles = CurrentInputModel?.ElementDivision?.SoilPiles;
            if (CurrentInputModel == null || soilPiles == null || soilPiles.Count == 0)
            {
                MessageService.Show("杭要素分割が実行されていません。\n解析モデルをエクスポートするには、先に杭要素分割を実行してください。",
                    "エラー", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // MGT は荷重ケースの区別が無い 1 つのモデルなので、荷重ケースで変わるばね (液状化・前方杭/後方杭・杭頭の M-θ など) は
            // 1 組で書く。解析と違うところを保存の前に示す (同じ内容をファイルの先頭にも書く)。書けないものがあればここで止める。
            Output.MgtExporter exporter;
            try
            {
                exporter = new Output.MgtExporter(BuildExportModelFromCurrentInput());
                var notes = exporter.DescribeApproximations();
                if (notes.Count > 0 && MessageService.Show(
                        "MGT のモデルは、次の点で PileDesign の解析と違います。\n\n"
                        + string.Join("\n", notes.Select(n => "・" + n))
                        + "\n\nこのまま出力しますか？",
                        "MGT 出力", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes)
                    return;
            }
            catch (Exception ex)
            {
                MessageService.ShowSaveFailed("MGT", ex);
                return;
            }

            Microsoft.Win32.SaveFileDialog saveFileDialog = new()
            {
                Filter = "midas Gen MGT (*.mgt)|*.mgt|All files (*.*)|*.*",
                DefaultExt = ".mgt",
                FileName = "FEM_Model_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".mgt"
            };

            if (saveFileDialog.ShowDialog() == true)
            {
                try
                {
                    exporter.Export(saveFileDialog.FileName);
                    ShowToast($"MGT ファイルを作成しました");
                    // 出力先は後から参照したくなるのでステータスバーにも残す
                    StatusMessage = $"MGT ファイルを作成しました: {saveFileDialog.FileName}";
                }
                catch (Exception ex)
                {
                    MessageService.ShowSaveFailed("MGT", ex);
                }
            }
        }

        /// <summary>
        /// 現在の入力から FEM モデルを組み直す（エクスポート用）。
        ///
        /// 解析結果は載せないが、Y 方向解析の有無だけは出力内容に影響するため、
        /// 解析済みならその情報を引き継ぐ（MgtExporter は AnalysisStepResults の
        /// LoadCase.LoadAngle からしか参照しない）。
        /// </summary>
        // internal はテスト用 (SettlementDiscardAndExportTests)
        internal FEM.AnaModel BuildExportModelFromCurrentInput()
        {
            var modelling = new FEM.AnalysisModelling(CurrentInputModel);
            var model = new FEM.AnaModel(
                CurrentInputModel, modelling.Nodes, modelling.Beams, modelling.DummyBeams,
                modelling.RigidBodies, modelling.HorizontalSoilSprings, modelling.RotationalSprings);

            var analyzed = CurrentModel?.AnalysisStepResults;
            if (analyzed != null && analyzed.Count > 0)
            {
                model.AnalysisStepResults.Clear();
                foreach (var r in analyzed) model.AnalysisStepResults.Add(r);
            }

            return model;
        }

    }
}
