using PileDesign.Common.Logging;
using PileDesign.Models.InputData;
using PileDesign.ViewModels;
using PileDesign.Views;
using Serilog;
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using PileDesign.Services;

namespace PileDesign
{
    /// <summary>
    /// App.xaml の相互作用ロジック
    /// </summary>
    public partial class App : Application
    {
        /// <summary>
        /// いま編集している入力モデル。
        ///
        /// 以前はここが起動時に作った<b>別インスタンス</b>を保持し、以後どこからも
        /// 代入されなかった。ファイルを開いても計算例を読んでも中身は空のまま。
        /// 標高の入力欄はこの基準標高で Z へ逆変換していたため、基準標高を 0 以外に
        /// していると、入力した標高がそのまま Z として保存されていた
        /// (<see cref="Converters.ZElevationConverter"/>)。
        ///
        /// メイン画面の現在値を返す。起動前 (画面が組み上がる前) だけ空のモデルを返す。
        /// </summary>
        public static InputModel InputModel
            => CurrentMainViewModel?.CurrentInputModel ?? (_fallbackInputModel ??= new InputModel());

        /// <summary>メイン画面がまだ無いときの器。実運用では使われない。</summary>
        private static InputModel? _fallbackInputModel;

        /// <summary>
        /// 致命的例外時に緊急 AutoSave を呼び出すための MainWindowViewModel 参照。
        /// </summary>
        /// <remarks>
        /// setter が internal なのはテスト用。<see cref="InputModel"/> がここから引くので、
        /// 「編集中のモデルを返す」ことを画面なしで確かめられるようにしてある。
        /// </remarks>
        public static MainWindowViewModel? CurrentMainViewModel { get; internal set; }

        /// <summary>
        /// コマンドライン引数 `--open &lt;path&gt;` または `&lt;path&gt;` (位置引数) で指定された
        /// プロジェクトファイルパス。OnStartup でセットされ、MainWindow.Loaded で自動ロードされる。
        /// </summary>
        public static string? StartupFilePath { get; private set; }

        public App()
        {
            // 地域設定を最初に決める。以降に作る数値の文字列・読み取り・画面の書式がどの PC でも同じになるように
            // (小数点がカンマの地域・小数点を変えた PC で、表示と読み取りが食い違っていた。AppCulture 参照)
            PileDesign.Common.AppCulture.Apply();
            PileDesign.Common.AppCulture.ApplyToWpf();

            // ロギングを最優先で初期化 (それ自身が失敗しても続行)
            AppLog.Initialize();

            // 全 3 ソースの未捕捉例外をフック
            this.DispatcherUnhandledException += App_DispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += AppDomain_UnhandledException;
            TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;

            try
            {
                Log.Information("App constructor start");

                // ここでは ViewModel を作らない。
                //
                // 以前は作って CurrentMainViewModel に入れていたが、画面が実際に使うのは
                // MainWindow のコンストラクタが作るものなので、<b>誰も使わない空のモデル</b>を
                // 握り続けていた。緊急保存も App.InputModel もそちらを見ており、
                // 保存されるのは空、標高の逆変換も基準標高 0 のままだった。
                // CurrentMainViewModel は MainWindow が自分を登録する。

                Log.Information("App constructor complete");
            }
            catch (Exception ex)
            {
                Log.Fatal(ex, "App constructor failed");
                MessageService.Show(
                    $"アプリ起動時に致命的なエラーが発生しました。\n{ex.Message}\n\nログ: {AppLog.LogDirectory}",
                    "起動エラー", MessageBoxButton.OK, MessageBoxImage.Error);
                AppLog.Close();
                Environment.Exit(1);
            }
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            try
            {
                base.OnStartup(e);

                // コマンドライン引数の解析:
                //   PileDesign.exe --open project.pdj
                //   PileDesign.exe project.pdj            (位置引数、ファイル関連付け用)
                //   .json (旧形式) も同様に受け付ける
                StartupFilePath = ParseStartupFilePath(e.Args);

                // 起動の確認 (--self-check): 例題を開く・解析する・計算書を出すまでを通して終了コードで返す。
                // リリースの確認が、発行した exe をこれで起動する。確認のあいだはダイアログを出さない
                SelfCheckDirectory = PileDesign.ViewModels.SelfCheckRunner.ParseDirectory(e.Args);
                if (SelfCheckDirectory != null)
                {
                    PileDesign.Services.MessageService.IsUnattended = true;
                    Log.Information("起動の確認を行います: 出力先 {Dir}", SelfCheckDirectory);
                }
                if (!string.IsNullOrEmpty(StartupFilePath))
                {
                    Log.Information("Startup file requested: {Path}", StartupFilePath);
                }

                // 使用期限 (2026-12-05、利用者の指定。Services/TrialPeriod.cs: 発行した日から 30 日)。
                // 画面を作る前に見る。ファイルを開いたあとで止めると、開いた人には「落ちた」としか見えない。
                // 判定するのは TrialPeriod 1 か所で、ここは答えを受け取って出すだけ (バージョン情報も同じ答えを出す)。
                // 起動の確認は見た日の記録を書かない (利用者の置き場に触れない)。読むことはする
                Trial = TrialPeriod.Now(DateOnly.FromDateTime(DateTime.Now), TrialPeriod.BuiltOn, record: !IsSelfCheck);
                Log.Information("[使用期限] {Notice}", Trial.Notice);
                if (Trial.State == TrialState.Expired)
                {
                    // 黙って閉じない。何も言わずに終わると、起動しない PC の人には壊れたようにしか見えない
                    if (!IsSelfCheck)
                        MessageService.Show(Trial.Notice, "使用期限", MessageBoxButton.OK, MessageBoxImage.Warning);
                    Shutdown(IsSelfCheck ? 1 : 0);
                    return;
                }

                // .pdj 関連付けの自動パス追従:
                // 既に登録済みで、かつ登録パスが現在の exe と違う場合 (= exe を移動 or 別フォルダに更新)
                // のみサイレントに再登録する。未登録なら何もしない (勝手な登録は避ける)。
                try
                {
                    // 起動の確認では関連付けを書き換えない (発行先の一時的な exe を登録してしまう)
                    if (!IsSelfCheck && FileAssociationService.IsRegistered() &&
                        !FileAssociationService.IsRegisteredPathCurrent())
                    {
                        if (FileAssociationService.Register())
                        {
                            Log.Information("[FileAssociation] Path auto-refreshed to current exe");
                        }
                    }
                }
                catch (Exception assocEx)
                {
                    // 関連付けの失敗で起動を止めない
                    Log.Warning(assocEx, "[FileAssociation] Auto-refresh failed (non-fatal)");
                }

                // 表の列の幅と並びを覚える (起動の確認では利用者の設定に触れない)
                if (!IsSelfCheck)
                    PileDesign.Common.EnhancedDataGrid.ColumnLayoutStore = new PileDesign.Services.LayoutService();

                var mainWindow = new MainWindow();
                this.MainWindow = mainWindow;
                mainWindow.Show();

                Log.Information("MainWindow shown");

                if (SelfCheckDirectory is { } selfCheckDir)
                {
                    // 画面の読み込みが済んでから通す (例題の読み込みは画面の入口を使う)
                    mainWindow.Dispatcher.BeginInvoke(new Action(async () =>
                    {
                        int code = 1;
                        try
                        {
                            if (mainWindow.DataContext is PileDesign.ViewModels.MainWindowViewModel vm)
                                code = await PileDesign.ViewModels.SelfCheckRunner.RunAsync(vm, selfCheckDir);
                            else
                                Log.Error("起動の確認: 画面の ViewModel がありません");
                        }
                        catch (Exception ex) { Log.Error(ex, "起動の確認で例外"); }
                        Log.Information("起動の確認を終えました (終了コード {Code})", code);
                        Shutdown(code);
                    }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
                // 起動時の案内。ファイルを指定して起動した場合 (関連付けからのダブルクリック等) は
                // やりたいことが決まっているので邪魔をしない。
                else if (string.IsNullOrEmpty(StartupFilePath))
                {
                    TryShowWelcomeDialog(mainWindow);
                }
            }
            catch (Exception ex)
            {
                HandleFatalException(ex, source: "OnStartup");
            }
        }

        /// <summary>起動の確認 (<c>--self-check</c>) の出力先。通常の起動では null。</summary>
        public static string? SelfCheckDirectory { get; private set; }

        /// <summary>起動の確認として起動したか。</summary>
        public static bool IsSelfCheck => SelfCheckDirectory != null;

        /// <summary>
        /// 起動したときの使用期限の答え (<see cref="TrialPeriod"/>)。起動を通っていない (テストで画面だけ作った) ときは null。
        /// バージョン情報と起動の確認の報告はこれを出す (判定し直すと、見た日の記録を書いたり、起動と答えが食い違ったりする)。
        /// </summary>
        public static TrialVerdict? Trial { get; private set; }

        /// <summary>
        /// 起動時の案内ダイアログを表示し、選ばれた入口へ送る。
        /// 「次回から表示しない」を選ぶと <c>Settings.ShowWelcomeDialog</c> が false になり、
        /// 以後は出ない (リボンのヘルプタブから同じ入口に行ける)。
        ///
        /// 案内の失敗で起動を止めない。ログだけ残して通常の空プロジェクトで続行する。
        /// </summary>
        private static void TryShowWelcomeDialog(MainWindow mainWindow)
        {
            try
            {
                // App は Application を継承しており、素の Properties は Application.Properties を指す。
                // 設定は PileDesign.Properties なので完全修飾する。
                if (!PileDesign.Properties.Settings.Default.ShowWelcomeDialog) return;

                var dialog = new WelcomeDialog { Owner = mainWindow };
                dialog.ShowDialog();

                switch (dialog.Result)
                {
                    case WelcomeDialogResult.OpenExisting:
                        (mainWindow.DataContext as MainWindowViewModel)?
                            .OpenInputModelFileCommand.Execute(null);
                        break;

                    case WelcomeDialogResult.OpenSample:
                        mainWindow.ShowExamplesBackstage();
                        break;

                    case WelcomeDialogResult.ShowQuickStart:
                        MainWindowViewModel.OpenHelpWindowAt("quickstart", "クイックスタートガイド");
                        break;

                    // NewProject / None: 起動直後の空プロジェクトのまま何もしない
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Welcome dialog failed (non-fatal)");
            }
        }

        /// <summary>
        /// 起動時引数からファイルパスを抽出する。`--open path` または最初の位置引数を採用。
        /// 存在しないファイルは null を返す (エラーダイアログは MainWindow 側に任せる)。
        /// </summary>
        private static string? ParseStartupFilePath(string[] args)
        {
            if (args == null || args.Length == 0) return null;

            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i];
                if (string.Equals(a, "--open", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(a, "-o", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < args.Length)
                    {
                        var p = args[i + 1];
                        if (File.Exists(p)) return p;
                    }
                    continue;
                }
                // 位置引数: スイッチ系 (--, -) でない最初の引数がパス
                if (!a.StartsWith("-") && File.Exists(a)) return a;
            }
            return null;
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Log.Information("App exiting (code={Code})", e.ApplicationExitCode);
            // 操作ごとの所要時間の集計 (遅い操作の見当を付けるため)
            try { PileDesign.Common.PerfLog.WriteSummary(); } catch (Exception ex) { Log.Warning(ex, "性能の集計を書けませんでした"); }
            AppLog.Close();
            base.OnExit(e);
        }

        // --- 未捕捉例外ハンドラ -----------------------------------------------

        private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            if (IsBenignSuppressible(e.Exception, out string? reason))
            {
                Log.Debug("Suppressed benign exception ({Reason}): {Type} HResult=0x{HR:X8}",
                    reason, e.Exception.GetType().Name,
                    e.Exception is System.Runtime.InteropServices.COMException c ? c.HResult : 0);
                e.Handled = true;
                return;
            }

            // UI スレッドの未捕捉例外: アプリ状態は破損していない可能性があるため、続行可で扱う。
            HandleFatalException(e.Exception, source: "DispatcherUnhandledException", canContinue: true);
            e.Handled = true;
        }

        private void AppDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            var ex = e.ExceptionObject as Exception ?? new Exception($"Non-Exception throw: {e.ExceptionObject}");
            if (IsBenignSuppressible(ex, out string? reason))
            {
                Log.Debug("Suppressed benign AppDomain exception ({Reason}): {Type}", reason, ex.GetType().Name);
                return;
            }
            // AppDomain は CLR がプロセスを落とす経路なので続行不可。
            HandleFatalException(ex, source: "AppDomain.UnhandledException", canContinue: false);
            // IsTerminating の場合は CLR が直後にプロセスを落とすので Environment.Exit は不要
        }

        private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            // AggregateException の中身が全て良性なら握りつぶす
            bool allBenign = true;
            string? firstReason = null;
            foreach (var inner in e.Exception.Flatten().InnerExceptions)
            {
                if (!IsBenignSuppressible(inner, out string? r))
                {
                    allBenign = false;
                    break;
                }
                firstReason ??= r;
            }
            if (allBenign)
            {
                Log.Debug("Suppressed benign unobserved task exception ({Reason})", firstReason ?? "unknown");
                e.SetObserved();
                return;
            }

            // 未観測の Task 例外で<b>アプリを終了しない</b>。
            //
            // .NET Core ではこの種の例外はプロセスを落とさないのが仕様で、しかも通知は
            // 「その例外が回収されたとき」に来る。つまり原因となった処理が終わったずっと後、
            // 無関係な操作の最中に「致命的エラー」が出て終了する。原因の特定が難しいうえ、
            // 通知はファイナライザのスレッドで来るので、ダイアログすら出ないことがある
            // (ケース並列のキャンセルで実際にそうなっていた)。
            //
            // 記録と作業の退避までにとどめて続行する。アプリが動いていれば利用者は
            // 自分で保存できる。
            Log.Error(e.Exception, "Unobserved task exception (記録のみ・アプリは継続します)");
            try
            {
                var path = CurrentMainViewModel?.TryEmergencyAutoSave();
                if (!string.IsNullOrEmpty(path))
                    Log.Information("Emergency AutoSave saved to {Path}", path);
            }
            catch (Exception inner)
            {
                Log.Error(inner, "Emergency AutoSave after unobserved task exception failed");
            }
            e.SetObserved(); // CLR にプロセスを落とさせない
        }

        /// <summary>
        /// アプリの動作に支障のない既知の良性例外なら true。
        /// 該当しない例外はログ Fatal + 致命的処理へ進める。
        /// </summary>
        private static bool IsBenignSuppressible(Exception ex, out string? reason)
        {
            reason = null;
            if (ex == null) return false;

            // COMException: IME/TextStore / WebView2 シャットダウン時の中断系
            if (ex is System.Runtime.InteropServices.COMException com)
            {
                int hr = com.HResult;
                switch (unchecked((uint)hr))
                {
                    case 0x80040206: reason = "TS_E_NOLOCK (IME)";       return true;
                    case 0x80040207: reason = "TS_E_NOSELECTION (IME)";  return true;
                    case 0x80004004: reason = "E_ABORT (WebView2 等)";   return true;
                }
            }

            // ユーザー/シャットダウン要因のキャンセル例外は無害。
            // 通常はキャンセル元で観測されるべきだが、observation 漏れで globalに来てもアプリは落とさない。
            if (ex is OperationCanceledException)
            {
                reason = "OperationCanceled (タスクキャンセル)";
                return true;
            }

            // WPF 既知バグ (dotnet/wpf#4786): UI オートメーション（ナレーター・タッチキーボード等）が
            // ウィンドウ名を取得する最中にタイトル文字列が変化すると、WindowAutomationPeer.GetNameCore の
            // GetWindowText がバッファ競合で Win32Exception
            // （「システム コールに渡されるデータ領域が小さすぎます」ERROR_INSUFFICIENT_BUFFER）を投げる。
            // 単なる読み取り競合でアプリ状態には影響しないため抑制する。
            // （MainWindow には AutomationProperties.Name を設定して発生源自体も塞いでいるが、
            //   他ウィンドウ・他 UIA 経路の保険として残す）
            if (ex is System.ComponentModel.Win32Exception
                && ex.StackTrace is string st
                && st.Contains("System.Windows.Automation.Peers"))
            {
                reason = "UIA GetNameCore タイトル競合 (WPF 既知バグ dotnet/wpf#4786)";
                return true;
            }

            return false;
        }

        // --- 致命的例外の共通処理 ---------------------------------------------

        private bool _handlingFatal = false;

        /// <summary>
        /// 致命的エラーのダイアログを<b>画面のスレッドで</b>出す。
        ///
        /// <see cref="Services.MessageService"/> は親ウィンドウを決めるために
        /// <c>Application.Windows</c> を走査する。この一覧は画面のスレッドからしか触れず、
        /// 別のスレッド (AppDomain の未捕捉ハンドラなど) から呼ぶと例外になって、
        /// ダイアログが出ないまま終了していた。
        ///
        /// 画面のスレッドが例外で止まっている可能性もあるので、待つのは 30 秒まで。
        /// 出せなかったときは「終了」と同じ扱いにする。
        /// </summary>
        private static MessageBoxResult ShowFatalDialog(string msg, string title)
        {
            var dispatcher = Current?.Dispatcher;

            if (dispatcher == null || dispatcher.CheckAccess())
            {
                return MessageService.Show(msg, title,
                    MessageBoxButton.YesNo, MessageBoxImage.Error, MessageBoxResult.No);
            }

            try
            {
                return dispatcher.Invoke(
                    () => MessageService.Show(msg, title,
                        MessageBoxButton.YesNo, MessageBoxImage.Error, MessageBoxResult.No),
                    System.Windows.Threading.DispatcherPriority.Normal,
                    System.Threading.CancellationToken.None,
                    TimeSpan.FromSeconds(30));
            }
            catch (Exception ex)
            {
                Log.Error(ex, "致命的エラーのダイアログを画面のスレッドで出せません");
                return MessageBoxResult.No;
            }
        }

        /// <summary>
        /// 全ハンドラから集約される致命的例外処理:
        ///   1) ログに Fatal で記録
        ///   2) 緊急 AutoSave を試行 (作業中データの退避)
        ///   3) クラッシュレポート zip を作成
        ///   4) ユーザーに退避先/レポート/ログ場所を含むダイアログを表示
        ///   5) canContinue=true かつユーザーが続行を選んだ場合のみ続行、それ以外は終了
        /// 多重呼び出し防止のためフラグでガードする。
        /// </summary>
        /// <param name="canContinue">UI スレッド未捕捉のように、アプリ状態が破損していない見込みがあり、
        /// ユーザーに続行を提示してよい場合に true。AppDomain / 未観測 Task のように
        /// CLR がプロセスを落とす経路、または状態不明な経路では false。</param>
        private void HandleFatalException(Exception ex, string source, bool canContinue = false)
        {
            if (_handlingFatal)
            {
                // 入れ子の致命的例外。ログだけ残して握りつぶす。
                try { Log.Fatal(ex, "Recursive fatal exception from {Source}", source); } catch { }
                return;
            }
            _handlingFatal = true;

            string emergencySavePath = "(緊急保存に失敗)";
            string? emergencyPathOrNull = null;
            try
            {
                Log.Fatal(ex, "Fatal exception from {Source}", source);

                emergencyPathOrNull = CurrentMainViewModel?.TryEmergencyAutoSave();
                if (!string.IsNullOrEmpty(emergencyPathOrNull))
                {
                    emergencySavePath = emergencyPathOrNull;
                    Log.Information("Emergency AutoSave saved to {Path}", emergencyPathOrNull);
                }
            }
            catch (Exception inner)
            {
                try { Log.Error(inner, "Emergency AutoSave path retrieval failed"); } catch { }
            }

            // クラッシュレポート zip を作成 (失敗しても続行)
            string? crashReportPath = null;
            try
            {
                crashReportPath = CrashReporter.TryCreateReport(ex, source, emergencyPathOrNull);
            }
            catch (Exception inner)
            {
                try { Log.Error(inner, "CrashReporter invocation failed"); } catch { }
            }

            try
            {
                var reportLine = string.IsNullOrEmpty(crashReportPath)
                    ? "クラッシュレポート: (作成に失敗)"
                    : $"クラッシュレポート (開発元への共有用):\n  {crashReportPath}";

                string title;
                string actionPrompt;
                if (canContinue)
                {
                    title = "予期しないエラー (続行可能)";
                    actionPrompt =
                        "「はい」を押すと作業を続けます。内部の状態が不整合になっている場合があるため、\n" +
                        "作業内容を別名で保存してから再起動してください。\n" +
                        "「いいえ」を押すとアプリを終了します。\n" +
                        "ログ・クラッシュレポートは上記の場所に保存済みです。";
                }
                else
                {
                    title = "致命的エラー";
                    actionPrompt =
                        "「はい」を押すとクラッシュレポートのフォルダを開きます。\n" +
                        "次回起動時に「最近開いたファイル」または上記の自動保存ファイルから復元できます。";
                }

                var msg =
                    (canContinue
                        ? "予期しないエラーが発生しました。続行を試みるかアプリを終了するか選択してください。\n"
                        : "予期しないエラーが発生しました。アプリケーションを終了します。\n") +
                    "━━━━━━━━━━━━━━━━━━━━━━━━━\n" +
                    $"エラー: {ex.GetType().Name}\n" +
                    $"内容: {ex.Message}\n\n" +
                    $"作業中のデータを退避しました:\n  {emergencySavePath}\n\n" +
                    $"{reportLine}\n\n" +
                    $"ログ: {AppLog.LogDirectory}\n\n" +
                    actionPrompt;

                var result = ShowFatalDialog(msg, title);

                if (canContinue)
                {
                    if (result == MessageBoxResult.Yes)
                    {
                        Log.Warning("User chose to CONTINUE after fatal exception from {Source}", source);
                        _handlingFatal = false; // 次の例外を再度処理できるよう解除
                        return;                  // 終了せず続行
                    }
                    // else: そのまま終了処理へ
                }
                else
                {
                    if (result == MessageBoxResult.Yes && !string.IsNullOrEmpty(crashReportPath))
                    {
                        CrashReporter.TryOpenInExplorer(crashReportPath);
                    }
                }
            }
            catch
            {
                // ダイアログ表示すら失敗するなら諦めて落ちる
            }

            AppLog.Close();
            Environment.Exit(1);
        }
    }
}
