using Microsoft.VisualStudio.TestTools.UnitTesting;
using PileDesign.Services;
using System;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;

namespace TestProject1
{
    /// <summary>
    /// 使用期限。発行した日 (Release で組んだ日) から 30 日で切れ、過ぎた版は起動しない (2026-12-05)。
    ///
    /// <para>利用者の指定 (「StructPDF と同様に、パブリッシュから 1 か月のみ実行が可能にできますか」)。
    /// 決まりは StructPdf の TrialPeriod にそろえている: 手元で組んだもの (Debug) には期限がない、期限の当日は使える、
    /// 見たいちばん後ろの日を版ごとに覚えて時計の巻き戻しに備える、狂った時計の日付は期限の翌日で頭打ちにする。</para>
    ///
    /// <para>判定 (<see cref="TrialPeriod.Check"/>) は何も読み書きしないので、時計も記録も触らずに見る。
    /// 記録を読み書きする経路は組んだ日を渡して走らせる (記録はテストの一時フォルダ <c>AppDataPaths</c> に書かれる)。
    /// 版ごとに別の組んだ日を使い、テスト同士で記録を取り合わない。</para>
    /// </summary>
    [TestClass]
    public class TrialPeriodTests
    {
        private static readonly DateOnly Built = new(2026, 12, 5);

        /// <summary>手元で組んだもの (組んだ日が埋まっていない版) には期限がないこと。開発の最中に期限で止まると直せなくなる。</summary>
        [TestMethod]
        public void ABuildWithNoDateNeverExpires()
        {
            var verdict = TrialPeriod.Check(null, new DateOnly(2099, 1, 1), null);
            Assert.AreEqual(TrialState.NoLimit, verdict.State);
            Assert.IsNull(verdict.Until);
            StringAssert.Contains(verdict.Notice, "使用期限はありません");

            // 組み方 (Debug / Release) に左右されない形で見る。日付を渡して「期限を持たない版」そのものを見る
            Assert.AreEqual(TrialState.NoLimit, TrialPeriod.Now(new DateOnly(2099, 1, 1), builtOn: null).State);
        }

        /// <summary>組んだ日から <see cref="TrialPeriod.Days"/> 日。期限の当日はまだ使える (「まで使えます」と言っているので)。</summary>
        [TestMethod]
        [DataRow(0, TrialState.Running)]
        [DataRow(1, TrialState.Running)]
        [DataRow(TrialPeriod.Days - 1, TrialState.Running)]
        [DataRow(TrialPeriod.Days, TrialState.Running)]
        [DataRow(TrialPeriod.Days + 1, TrialState.Expired)]
        [DataRow(TrialPeriod.Days + 400, TrialState.Expired)]
        public void ItRunsForTheStatedNumberOfDays(int after, TrialState expected)
        {
            var verdict = TrialPeriod.Check(Built, Built.AddDays(after), null);
            Assert.AreEqual(expected, verdict.State);
            Assert.AreEqual(Built.AddDays(TrialPeriod.Days), verdict.Until);
        }

        /// <summary>1 か月 (利用者の言い方) を 30 日として数えること。</summary>
        [TestMethod]
        public void TheTermIsThirtyDays() => Assert.AreEqual(30, TrialPeriod.Days);

        /// <summary>残りの日数と期限の日を言うこと。切れた日に初めて知るのでは仕事が止まる。</summary>
        [TestMethod]
        public void ItSaysHowManyDaysAreLeft()
        {
            var verdict = TrialPeriod.Check(Built, Built.AddDays(TrialPeriod.Days - 7), null);
            Assert.AreEqual(TrialState.Running, verdict.State);
            Assert.AreEqual(7, verdict.DaysLeft);
            StringAssert.Contains(verdict.Notice, "あと 7 日");
            StringAssert.Contains(verdict.Notice, "まで使えます");
            StringAssert.Contains(verdict.Notice, $"{verdict.Until:yyyy年M月d日}");
        }

        /// <summary>過ぎたら、いつまでだったかと次の手を言うこと。黙って閉じると壊れたようにしか見えない。</summary>
        [TestMethod]
        public void WhenItIsOverItSaysUntilWhenAndWhatToDo()
        {
            var verdict = TrialPeriod.Check(Built, Built.AddDays(TrialPeriod.Days + 1), null);
            Assert.AreEqual(TrialState.Expired, verdict.State);
            Assert.AreEqual(0, verdict.DaysLeft);
            StringAssert.Contains(verdict.Notice, "使用期限");
            StringAssert.Contains(verdict.Notice, "過ぎました");
            StringAssert.Contains(verdict.Notice, "新しい版");
        }

        /// <summary>時計を巻き戻しても、見た日より前へは戻らないこと (切れたあと PC の日付を戻せば何度でも延びる、を防ぐ)。</summary>
        [TestMethod]
        public void TurningTheClockBackDoesNotBuyMoreDays()
        {
            var over = Built.AddDays(TrialPeriod.Days + 30);
            Assert.AreEqual(TrialState.Expired, TrialPeriod.Check(Built, over, over).State);

            // そのあと PC の日付を組んだ日まで戻しても、覚えているほうで判定する
            Assert.AreEqual(TrialState.Expired, TrialPeriod.Check(Built, Built, over).State);
            Assert.AreEqual(TrialState.Expired, TrialPeriod.Check(Built, new DateOnly(2000, 1, 1), over).State);

            // 覚えが無ければ、PC の言う今日のまま (記録を消されたとき)
            Assert.AreEqual(TrialState.Running, TrialPeriod.Check(Built, Built, null).State);

            // 覚えより先へ進んだ日は、そのまま効く
            Assert.AreEqual(TrialState.Running, TrialPeriod.Check(Built, Built.AddDays(10), Built.AddDays(5)).State);
        }

        /// <summary>
        /// 狂った時計の日付は、この版の期限より先へは効かないこと。頭打ちにしないと、PC の時計が大きく進んでいた日の
        /// 記録が残り、時計を直しても効き続ける。頭打ちは期限の翌日 (当日にすると、切れたあと時計を戻せば最後の 1 日が戻る)。
        /// </summary>
        [TestMethod]
        public void AWildClockCannotReachPastThisBuild()
        {
            var until = Built.AddDays(TrialPeriod.Days);
            Assert.AreEqual(until.AddDays(1), TrialPeriod.Watermarked(Built, Built.AddDays(1500)));
            Assert.AreEqual(Built.AddDays(3), TrialPeriod.Watermarked(Built, Built.AddDays(3)));

            // 期限の翌日を見た記録は、時計を期限の当日へ戻しても期限切れのまま
            Assert.AreEqual(TrialState.Expired, TrialPeriod.Check(Built, until, until.AddDays(1)).State);
        }

        /// <summary>PC の日付のせいで切れているときは、そう言うこと (今日はまだ期限内)。言わなければ直す手がかりが無い。</summary>
        [TestMethod]
        public void ItSaysWhenTheClockIsTheReason()
        {
            var until = Built.AddDays(TrialPeriod.Days);
            var byClock = TrialPeriod.Check(Built, Built.AddDays(1), Built.AddDays(1500));
            Assert.AreEqual(TrialState.Expired, byClock.State);
            StringAssert.Contains(byClock.Notice, "この PC の日付");

            var byTime = TrialPeriod.Check(Built, until.AddDays(1), null);
            Assert.AreEqual(TrialState.Expired, byTime.State);
            Assert.IsFalse(byTime.Notice.Contains("この PC の日付", StringComparison.Ordinal));
            StringAssert.Contains(byTime.Notice, "新しい版");
        }

        /// <summary>記録は進めるだけで、既に持っている日は書き直さないこと。順番を掴めなければ書かないこと。</summary>
        [TestMethod]
        public void TheWatermarkIsWrittenOnlyWhenItMovesForward()
        {
            var today = new DateOnly(2026, 12, 10);
            Assert.AreEqual(today, TrialPeriod.ToKeep(seen: null, mark: today, holds: true));
            Assert.IsNull(TrialPeriod.ToKeep(seen: today, mark: today, holds: true), "同じ日を書き直しています");
            Assert.AreEqual(today.AddDays(1), TrialPeriod.ToKeep(seen: today, mark: today.AddDays(1), holds: true));
            Assert.IsNull(TrialPeriod.ToKeep(seen: today, mark: today.AddDays(-9), holds: true), "時計が戻った日で記録を戻しています");

            // 待ちきれなかった (別の起動がいま書いている) ときは、書く値が在っても書かない
            Assert.IsNull(TrialPeriod.ToKeep(seen: null, mark: today, holds: false), "順番を掴めていないのに書いています");
        }

        /// <summary>断られただけ (権限・I/O) のときは、相手が居るかもしれないので書かない。仕掛けそのものが無いときだけ書く。</summary>
        [TestMethod]
        public void BeingRefusedIsNotTheSameAsBeingAlone()
        {
            Assert.IsTrue(TrialPeriod.Alone(new NotSupportedException()));
            Assert.IsTrue(TrialPeriod.Alone(new PlatformNotSupportedException()));
            Assert.IsFalse(TrialPeriod.Alone(new UnauthorizedAccessException()));
            Assert.IsFalse(TrialPeriod.Alone(new IOException()));
            Assert.IsFalse(TrialPeriod.Alone(new WaitHandleCannotBeOpenedException()));
        }

        /// <summary>版ごとに別の記録へ書くこと。1 つだと、新しい版の起動が古い版の記録を上書きし、巻き戻しの守りが外れる。</summary>
        [TestMethod]
        public void EachBuildKeepsItsOwnWatermarkFile()
        {
            Assert.AreEqual("trial-2026-11-01.json", TrialPeriod.FileFor(new DateOnly(2026, 11, 1)));
            Assert.AreNotEqual(TrialPeriod.FileFor(new DateOnly(2026, 11, 1)), TrialPeriod.FileFor(new DateOnly(2026, 11, 18)));
        }

        /// <summary>
        /// 記録を読み書きする経路を通しで見る: 期限の先を一度見たら、PC の日付を戻しても期限切れのまま。
        /// 別の版の記録は効かない。記録はテストの一時フォルダに書かれる (利用者の置き場に触れない)。
        /// </summary>
        [TestMethod]
        public void TheRecordKeepsTheFurthestDayPerBuild()
        {
            var built = new DateOnly(2001, 3, 7);   // ほかのテストと記録を取り合わない日
            var other = new DateOnly(2001, 3, 9);
            string path = TrialPeriod.PathFor(built);
            StringAssert.StartsWith(path, PileDesign.Common.AppDataPaths.Root, "記録を利用者の置き場に書いています");
            try
            {
                Assert.AreEqual(TrialState.Running, TrialPeriod.Now(built.AddDays(2), built).State);
                Assert.AreEqual(built.AddDays(2), TrialPeriod.Seen(built));

                // 期限の先を見た → 記録は期限の翌日で頭打ち
                Assert.AreEqual(TrialState.Expired, TrialPeriod.Now(built.AddDays(500), built).State);
                Assert.AreEqual(built.AddDays(TrialPeriod.Days + 1), TrialPeriod.Seen(built));

                // PC の日付を戻しても期限切れのまま。理由に PC の日付を挙げる
                var back = TrialPeriod.Now(built.AddDays(1), built);
                Assert.AreEqual(TrialState.Expired, back.State, "時計を戻すと使えるようになります");
                StringAssert.Contains(back.Notice, "この PC の日付");

                // 別の版は、この版の記録に引きずられない
                Assert.AreEqual(TrialState.Running, TrialPeriod.Now(other.AddDays(1), other).State, "別の版の記録が効いています");

                // 起動の確認 (--self-check) は記録を読むが書かない
                var third = new DateOnly(2001, 3, 11);
                Assert.AreEqual(TrialState.Running, TrialPeriod.Now(third.AddDays(1), third, record: false).State);
                Assert.IsFalse(File.Exists(TrialPeriod.PathFor(third)), "記録しない指定なのに書きました");
            }
            finally
            {
                foreach (var d in new[] { built, other })
                    try { File.Delete(TrialPeriod.PathFor(d)); } catch { /* 一時フォルダなので残っても害はない */ }
            }
        }

        /// <summary>壊れた記録・別の版の印を持つ記録は読まないこと (読めない記録で起動を止めない)。</summary>
        [TestMethod]
        public void ABrokenOrForeignRecordIsIgnored()
        {
            var built = new DateOnly(2001, 4, 2);
            string path = TrialPeriod.PathFor(built);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, """{"Seen":"2030-01-01","Built":"2001-01-01"}""");
                Assert.IsNull(TrialPeriod.Seen(built), "別の版の印を持つ記録を読んでいます");

                File.WriteAllText(path, "{ 壊れている");
                Assert.IsNull(TrialPeriod.Seen(built));
                Assert.AreEqual(TrialState.Running, TrialPeriod.Now(built.AddDays(1), built).State, "壊れた記録で起動を止めています");
            }
            finally { try { File.Delete(path); } catch { } }
        }

        /// <summary>
        /// 組んだ日を埋め込みから読むこと。読み方が壊れると、配った版が「期限を持たない版」として通る (いちばん静かな壊れ方)。
        /// 埋め込むのは Release だけであることも、組み方の記述で留める。
        /// </summary>
        [TestMethod]
        public void TheBuildDateIsReadFromTheAssembly()
        {
            Assert.AreEqual(new DateOnly(2026, 11, 17), TrialPeriod.Read(Mocked("2026-11-17")));
            Assert.IsNull(TrialPeriod.Read(Mocked("きのう")));
            Assert.IsNull(TrialPeriod.Read(Mocked("2026/11/17")));

            string csproj = TestSource.Read("Graphics_r1", "PileDesign.csproj");
            int item = csproj.IndexOf("<_Parameter1>BuildDate</_Parameter1>", StringComparison.Ordinal);
            Assert.IsTrue(item >= 0, "PileDesign.csproj が組んだ日 (BuildDate) を埋め込んでいません。発行した版に期限が付きません");
            int group = csproj.LastIndexOf("<ItemGroup", item, StringComparison.Ordinal);
            Assert.IsTrue(group >= 0 && csproj.IndexOf("'$(Configuration)' == 'Release'", group, StringComparison.Ordinal) is int cond && cond >= 0 && cond < item,
                "組んだ日を Release 以外でも埋め込んでいます。手元で組んだ版 (Debug) にも期限が付き、開発とテストが止まります");

            // 発行は Release で行う (発行した版に必ず埋まる)
            StringAssert.Contains(TestSource.Read("Graphics_r1", "Properties", "PublishProfiles", "FolderProfile.pubxml"),
                "<Configuration>Release</Configuration>");
        }

        /// <summary>その字を BuildDate として持つ、その場限りのアセンブリ。</summary>
        private static Assembly Mocked(string date)
        {
            var made = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName($"trial-{Guid.NewGuid():N}"), AssemblyBuilderAccess.Run);
            made.SetCustomAttribute(new CustomAttributeBuilder(
                typeof(AssemblyMetadataAttribute).GetConstructor([typeof(string), typeof(string)])!,
                ["BuildDate", date]));
            return made;
        }

        /// <summary>
        /// 起動は、画面を作る前に期限を見て、過ぎていたら知らせて閉じること。画面やファイルを開いたあとで止めると「落ちた」としか見えない。
        /// 起動の確認 (--self-check) は記録を書かない (利用者の置き場に触れない)。
        /// </summary>
        [TestMethod]
        public void StartupChecksTheTermBeforeTheMainWindow()
        {
            string app = TestSource.Read("Graphics_r1", "App.xaml.cs");
            string startup = TestSource.MethodBody(app, "protected override void OnStartup(StartupEventArgs e)");
            int check = startup.IndexOf("TrialPeriod.Now(", StringComparison.Ordinal);
            int window = startup.IndexOf("new MainWindow()", StringComparison.Ordinal);
            int selfCheck = startup.IndexOf("SelfCheckRunner.ParseDirectory", StringComparison.Ordinal);
            Assert.IsTrue(check >= 0, "起動で使用期限を見ていません");
            Assert.IsTrue(window > check, "メイン画面を作ってから使用期限を見ています");
            Assert.IsTrue(selfCheck >= 0 && selfCheck < check, "起動の確認かどうかを決める前に使用期限を見ています (記録を書くかを決められない)");
            StringAssert.Contains(startup, "TrialState.Expired");
            StringAssert.Contains(startup, "record: !IsSelfCheck");

            // 判定を 2 か所に持たない (バージョン情報は起動の答えを出すだけ)
            string about = TestSource.Read("Graphics_r1", "Views", "AboutWindow.xaml.cs");
            Assert.IsFalse(about.Contains("TrialPeriod.Now(", StringComparison.Ordinal), "バージョン情報が使用期限を判定し直しています (記録を書き、起動と答えが食い違いうる)");
        }
    }
}
