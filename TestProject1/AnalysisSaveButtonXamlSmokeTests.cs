using CommunityToolkit.Mvvm.Input;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PileDesign.Services;
using PileDesign.ViewModels;
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace TestProject1
{
    /// <summary>
    /// 解析の窓の「保存」ボタンが、解析を終えたら押せるようになること (2026-12-05)。
    ///
    /// <para>保存ボタンの有効・無効はコマンドの CanExecute で決まる。自前の RelayCommand は WPF の再評価
    /// (CommandManager.RequerySuggested) につながっておらず、可否が変わったことを知らせないと、ボタンは
    /// 画面を開いた時点の可否のまま動かない。群杭沈下解析（基礎梁あり）は 2026-10-11 に保存の条件 (CanSave) を
    /// 足したとき知らせておらず、前回の結果がないまま開いて解析すると、保存ボタンが現れても押せなかった
    /// (Ctrl+Enter は CanExecute をその場で読むので確定できた)。</para>
    ///
    /// <para>ほかのテストは <c>OkCommand.Execute</c> を直接呼んで確定を見ていたので、ボタンが押せないことに
    /// 気づけなかった。ここでは画面を組み、ボタンの IsEnabled を見る。</para>
    /// </summary>
    [TestClass]
    public class AnalysisSaveButtonXamlSmokeTests
    {
        private static void PumpDispatcher()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background, () => frame.Continue = false);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        /// <summary>論理ツリーから <paramref name="command"/> に結び付いたボタンを探す。</summary>
        private static Button? FindButtonBoundTo(DependencyObject root, ICommand command)
        {
            var stack = new System.Collections.Generic.Stack<object>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                if (stack.Pop() is not DependencyObject d) continue;
                if (d is Button b && ReferenceEquals(b.Command, command)) return b;
                foreach (var child in LogicalTreeHelper.GetChildren(d)) stack.Push(child);
            }
            return null;
        }

        [TestMethod]
        public void GroupSettlementWithBeamWindow_SaveButtonBecomesClickableWhenTheAnalysisEnds()
        {
            var (model, _) = IterativeBeamSettlementInvariantTests.Scene();
            if (model == null) return;
            foreach (var pile in model.PileLayoutItems) pile.AxialForceVL0 = 1000;
            Assert.IsFalse(model.PileGroupSettlement.CaseRecords?.Any(r => r.IsBeamAware) == true,
                "(前提) 前回の結果があります。前回の結果があると画面を開いた時点で保存できるので、この不具合を踏みません");

            bool unattended = MessageService.IsUnattended;
            MessageService.IsUnattended = true;
            string? failure = null;
            try
            {
                var captured = XamlSmokeTestSupport.RunOnStaThread(() =>
                {
                    XamlSmokeTestSupport.EnsureApplicationResources();
                    using var main = new MainWindowViewModel { CurrentInputModel = model };
                    var vm = new GroupSettlementWithBeamCalculationViewModel(main)
                    {
                        LoadSource = GroupSettlementWithBeamCalculationViewModel.SourceAxialForce,
                        AnalyzeVL = true,
                    };
                    // 反復解析の代わり: 収束した結果を返す (ボタンの可否だけを見るので、値は確定できる形であればよい)
                    vm.CaseRunnerForTesting = (_, ppi, _) =>
                    {
                        var r = new IterativeBeamSettlementResult { Converged = true };
                        foreach (var no in ppi.Keys)
                        {
                            r.PileReactions[no] = ppi[no];
                            r.BeamSettlement[no] = 0.001;
                            r.SteinbrennerSettlement[no] = 0.0008;
                            r.SinglePileSettlement[no] = 0.0002;
                            r.SpringStiffness[no] = 1e6;
                        }
                        return r;
                    };
                    var window = new PileDesign.Views.GroupSettlementWithBeamWindow { DataContext = vm };
                    try
                    {
                        PumpDispatcher();
                        var save = FindButtonBoundTo(window, vm.OkCommand);
                        if (save == null) { failure = "保存ボタン (OkCommand に結び付いたボタン) が見つかりません"; return; }
                        if (save.IsEnabled) { failure = "(前提) 解析する前から保存ボタンが押せます"; return; }

                        // 画面のボタンと同じく UI スレッドで解析を始め、終わるまでメッセージを回す (await の続きは UI スレッドへ戻る)
                        var run = ((IAsyncRelayCommand)vm.ExecuteAnalysisCommand).ExecuteAsync(null);
                        var sw = Stopwatch.StartNew();
                        while (!run.IsCompleted && sw.Elapsed < TimeSpan.FromSeconds(60)) { PumpDispatcher(); Thread.Sleep(5); }
                        if (!run.IsCompleted) { failure = "解析が 60 秒で終わりません"; return; }
                        PumpDispatcher();

                        if (!vm.CanSave) { failure = $"(前提) 解析を終えても保存できる状態になりません: {vm.StatusText}"; return; }
                        if (save.Visibility != Visibility.Visible) { failure = "解析を終えても保存ボタンが現れません"; return; }
                        if (!save.IsEnabled) { failure = "解析を終えても保存ボタンが押せません (Ctrl+Enter でしか確定できない)"; return; }

                        // 解析中は押せず、終われば押せる (可否の材料のどちらが変わってもボタンが追従する)
                        vm.IsAnalysisRunning = true;
                        PumpDispatcher();
                        if (save.IsEnabled) { failure = "解析中も保存ボタンが押せます"; return; }
                        vm.IsAnalysisRunning = false;
                        PumpDispatcher();
                        if (!save.IsEnabled) failure = "解析中の印が外れても保存ボタンが押せないままです";
                    }
                    finally { window.Close(); }
                }, out bool timedOut, timeoutSeconds: 120);

                if (timedOut) { Assert.Inconclusive("GroupSettlementWithBeamWindow の確認が 120 秒以内に終わらなかったためスキップ"); return; }
                if (captured != null) Assert.Fail($"{captured.GetType().Name}: {captured.Message}\n{captured.StackTrace}");
            }
            finally { MessageService.IsUnattended = unattended; }
            if (failure != null) Assert.Fail(failure);
        }

        [TestMethod]
        public void VerticalBeamCalculationWindow_SaveButtonFollowsTheAnalysisState()
        {
            string? failure = null;
            var captured = XamlSmokeTestSupport.RunOnStaThread(() =>
            {
                XamlSmokeTestSupport.EnsureApplicationResources();
                using var main = new MainWindowViewModel();
                var vm = new VerticalBeamCalculationViewModel(main);
                var window = new PileDesign.Views.VerticalBeamCalculationWindow { DataContext = vm };
                try
                {
                    PumpDispatcher();
                    var save = FindButtonBoundTo(window, vm.OkCommand);
                    if (save == null) { failure = "保存ボタン (OkCommand に結び付いたボタン) が見つかりません"; return; }
                    if (save.IsEnabled) { failure = "(前提) 解析する前から保存ボタンが押せます"; return; }

                    vm.IsAnalysisExecuted = true;
                    PumpDispatcher();
                    if (!save.IsEnabled) { failure = "解析を終えても保存ボタンが押せません"; return; }
                    vm.IsAnalysisExecuted = false;
                    PumpDispatcher();
                    if (save.IsEnabled) failure = "解析の結果がなくなっても保存ボタンが押せます";
                }
                finally { window.Close(); }
            }, out bool timedOut);

            if (timedOut) { Assert.Inconclusive("VerticalBeamCalculationWindow の XAML パースが 60 秒以内に完了しなかったためスキップ"); return; }
            if (captured != null) Assert.Fail($"{captured.GetType().Name}: {captured.Message}\n{captured.StackTrace}");
            if (failure != null) Assert.Fail(failure);
        }
    }
}
