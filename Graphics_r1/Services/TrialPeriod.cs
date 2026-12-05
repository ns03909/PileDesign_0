using PileDesign.Common;
using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace PileDesign.Services
{
    /// <summary>使用期限の見立て。</summary>
    public enum TrialState
    {
        /// <summary>期限を持たない版 (手元で組んだもの。Debug)。</summary>
        NoLimit,

        /// <summary>まだ使える。</summary>
        Running,

        /// <summary>期限を過ぎた。</summary>
        Expired,
    }

    /// <summary>
    /// 使用期限の答え。<b>読む側は判定し直さない</b> (起動とバージョン情報で答えが食い違わないよう、結果そのものを持ち歩く)。
    /// </summary>
    /// <param name="State">いまの見立て。</param>
    /// <param name="Until">最後に使える日。期限を持たない版では null。</param>
    /// <param name="DaysLeft">あと何日か。期限を過ぎていれば 0、持たない版では -1。</param>
    /// <param name="Notice">利用者に出す 1 文。</param>
    public sealed record TrialVerdict(TrialState State, DateOnly? Until, int DaysLeft, string Notice);

    /// <summary>
    /// 使用期限。発行した日 (Release で組んだ日) から <see cref="Days"/> 日で切れ、過ぎた版は起動しない (2026-12-05)。
    ///
    /// <para>利用者の指定 (「StructPDF と同様に、パブリッシュから 1 か月のみ実行が可能にできますか」)。
    /// 決まりは StructPdf の TrialPeriod (2026-11-17 に入れ、11-18・11-19 のレビューで直したもの) にそろえている。
    /// 配った古い版がいつまでも使われると、直した不具合が配った先では直っていないことになる。</para>
    ///
    /// <para><b>判定するのはここ 1 か所。</b>起動 (<c>App.OnStartup</c>) とバージョン情報は答えを受け取って出すだけで、
    /// 日付を引き比べない。判定する所が 2 つあると、表示と止める・止めないが食い違う。</para>
    ///
    /// <para><b>手元で組んだもの (Debug) には期限がない。</b>組んだ日は Release で組んだときだけ埋め込む
    /// (<c>PileDesign.csproj</c>)。開発やテストの最中に期限で止まると、直すこともできなくなる。
    /// 発行 (FolderProfile) は Release なので、発行した版には必ず埋まる。</para>
    ///
    /// <para><b>時計の巻き戻しに備える。</b>見たいちばん後ろの日を版ごとの記録に残し、今日がそれより前なら記録のほうで判定する。
    /// 記録は <see cref="AppDataPaths"/> の下に置く (テストは一時フォルダへ向くので、利用者の記録に触れない)。</para>
    /// </summary>
    public static class TrialPeriod
    {
        /// <summary>
        /// 組んだ日から何日使えるか。
        /// <para>日付ではなく日数で持つので、発行のたびに書き換えなくてよい。発行し直せばその日から数え直す。</para>
        /// </summary>
        public const int Days = 30;

        /// <summary>この版の組んだ日。埋め込まれていなければ null (期限を持たない版)。</summary>
        public static DateOnly? BuiltOn { get; } = Read(typeof(TrialPeriod).Assembly);

        /// <summary>
        /// そのアセンブリに埋め込まれた組んだ日 (<c>AssemblyMetadata("BuildDate", "yyyy-MM-dd")</c>)。無い・読めないなら null。
        /// </summary>
        public static DateOnly? Read(Assembly assembly)
        {
            ArgumentNullException.ThrowIfNull(assembly);

            foreach (var said in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
            {
                if (!string.Equals(said.Key, "BuildDate", StringComparison.Ordinal)) continue;

                return DateOnly.TryParseExact(
                    said.Value ?? string.Empty, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var built)
                    ? built
                    : null;
            }

            return null;
        }

        /// <summary>
        /// 見立て。<b>何も読み書きしない</b> (渡された 3 つだけで決める。テストが時計も記録も触らずに済む)。
        /// </summary>
        /// <param name="built">組んだ日。null なら期限を持たない版。</param>
        /// <param name="today">PC の言う今日。</param>
        /// <param name="seen">これまでに見たいちばん後ろの日。無ければ null。</param>
        public static TrialVerdict Check(DateOnly? built, DateOnly today, DateOnly? seen)
        {
            if (built is not { } from)
                return new TrialVerdict(TrialState.NoLimit, null, -1, "この版に使用期限はありません。");

            var until = from.AddDays(Days);

            // 時計を巻き戻されても、見た日より前へは戻らない。期限が切れたあと PC の日付を戻すと、
            // 今日を読むだけでは何度でも延びる。
            //
            // 記録は<b>この版の期限の翌日で頭打ち</b>にする (StructPdf の 2026-11-18 のレビュー)。PC の時計が大きく狂っていた日に
            // 一度起動すると、頭打ちにしなければその日付が残り、時計を直しても効き続ける。狂った時計にできるのは
            // この版を終わらせることまで。期限の当日で頭打ちにすると、切れたあと時計を戻せば最後の 1 日が戻るので、翌日にする。
            var edge = until.AddDays(1);
            var held = seen is { } mark && mark > edge ? edge : seen;
            var now = held is { } last && last > today ? last : today;

            if (now > until)
            {
                // なぜ切れたのかを言い分ける。今日がまだ期限内なのに切れているなら、原因は PC の日付
                var why = today <= until
                    ? $"この PC の日付が {until:yyyy年M月d日} より先に進んでいた記録が残っています。日付を確かめたうえで、新しい版をお使いください。"
                    : "新しい版をお使いください。";

                return new TrialVerdict(TrialState.Expired, until, 0,
                    $"この版の使用期限（{until:yyyy年M月d日}）を過ぎました。{why}");
            }

            int left = until.DayNumber - now.DayNumber;
            return new TrialVerdict(TrialState.Running, until, left,
                $"この版は {until:yyyy年M月d日} まで使えます（あと {left} 日）。");
        }

        /// <summary>いまの見立て。この版の記録を読み、今日を書き足す。</summary>
        public static TrialVerdict Now() => Now(DateOnly.FromDateTime(DateTime.Now), BuiltOn);

        /// <summary>
        /// 今日と組んだ日を渡して判定する (テストが時計を動かさず、Debug でも Release でも同じことを確かめられるように)。
        /// </summary>
        /// <param name="today">PC の言う今日。</param>
        /// <param name="builtOn">組んだ日。null なら期限を持たない版 (記録も読み書きしない)。</param>
        /// <param name="record">
        /// 見た日を記録に書き足すか。起動の確認 (<c>--self-check</c>) は利用者の置き場に書かないので false。
        /// 読むことは常にする (巻き戻しの守りは判定に効かせる)。
        /// </param>
        public static TrialVerdict Now(DateOnly today, DateOnly? builtOn, bool record = true)
        {
            // 期限を持たない版には期限の窓が無いので、記録も持たない
            if (builtOn is not { } built) return Check(null, today, null);

            if (!record) return Check(built, today, Seen(built));

            // 読んで決めて書くまでを 1 つの手にする (StructPdf の 2026-11-19 のレビュー)。読んでから書くまでのあいだに
            // 別の起動がより後ろの日を書くと、こちらが古い日で上書きできた
            using var turn = Turn.Take(built);

            var seen = Seen(built);
            var verdict = Check(built, today, seen);
            var mark = Watermarked(built, today);

            if (ToKeep(seen, mark, turn.MayWrite) is { } write)
                Remember(built, write);

            return verdict;
        }

        /// <summary>
        /// 記録に書く日。今日そのものではなく、この版の期限の翌日で頭打ちにする (<see cref="Check"/> の注記)。
        /// </summary>
        public static DateOnly Watermarked(DateOnly built, DateOnly today)
        {
            var edge = built.AddDays(Days).AddDays(1);
            return today > edge ? edge : today;
        }

        /// <summary>
        /// この版の記録に書き足す日。書かなくてよければ null。
        /// <para>いちばん後ろの日を書く (戻す道は持たない)、記録が既にそれを持っているなら書かない、
        /// 順番を掴めていないなら書かない (別の起動がいま書いている。あとから読んだ古い日で踏まない)。</para>
        /// </summary>
        /// <param name="seen">この版の記録にある日。無ければ null。</param>
        /// <param name="mark">今日を頭打ちにした日 (<see cref="Watermarked"/>)。</param>
        /// <param name="holds">読んで決めて書くまでの順番を掴めたか。</param>
        public static DateOnly? ToKeep(DateOnly? seen, DateOnly mark, bool holds)
        {
            if (!holds) return null;
            return seen is { } kept && kept >= mark ? null : mark;
        }

        /// <summary>
        /// その断りが「順番を取る相手が居ない」ことを意味するか。
        /// <para>相手が居ないと言えるのは仕掛けそのものが無い場合だけ (<see cref="NotSupportedException"/>。
        /// <c>PlatformNotSupportedException</c> も含む)。権限や I/O で断られただけなら、別の起動が掴んでいるかもしれないので書かない。</para>
        /// </summary>
        public static bool Alone(Exception trouble) => trouble is NotSupportedException;

        /// <summary>
        /// 版ごとの記録の名前。
        /// <para>記録を 1 つにすると、新しい版を起動したときに古い版の記録が上書きされ、そのあと時計を戻して
        /// 古い版を起動すると巻き戻しの守りが外れる (StructPdf の 2026-11-18 のレビュー)。期限を過ぎた版の記録も消さない
        /// (時計をその期限内へ戻されたときに効くのはこの記録だけ。1 つ数十バイト)。</para>
        /// </summary>
        public static string FileFor(DateOnly built) => $"trial-{Stamp(built)}.json";

        /// <summary>その版の記録の置き場。</summary>
        internal static string PathFor(DateOnly built) => Path.Combine(AppDataPaths.Root, FileFor(built));

        /// <summary>
        /// その版の記録にある、これまでに見たいちばん後ろの日。無い・読めないなら null。
        /// <para>別の版の記録は読まない。守りたいのはこの版の期限で、発行し直せばその日から数え直すのが決まり。</para>
        /// </summary>
        public static DateOnly? Seen(DateOnly built)
        {
            try
            {
                string path = PathFor(built);
                if (!File.Exists(path)) return null;

                var mark = JsonSerializer.Deserialize<Watermark>(File.ReadAllText(path));

                // どの版の記録かが合わないものは読まない (手で置き換えられた・壊れた記録も同じ)
                if (!string.Equals(mark?.Built, Stamp(built), StringComparison.Ordinal)) return null;

                return DateOnly.TryParseExact(
                    mark?.Seen ?? string.Empty, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var seen)
                    ? seen
                    : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }

        /// <summary>見た日をこの版の記録へ書く。書けなくても止めない (巻き戻しに弱くなるだけで、期限そのものは組んだ日で効く)。</summary>
        private static void Remember(DateOnly built, DateOnly day)
        {
            try
            {
                string path = PathFor(built);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                byte[] json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                    new Watermark { Seen = Stamp(day), Built = Stamp(built) }));
                FileOperationService.WriteAtomically(path, s => s.Write(json, 0, json.Length));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Serilog.Log.Warning(e, "[使用期限] 見た日の記録を書けませんでした");
            }
        }

        /// <summary>日付の文字列。読むのも書くのも同じ形で (2 通りあると当たらない)。</summary>
        private static string Stamp(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private sealed class Watermark
        {
            public string? Seen { get; set; }

            /// <summary>どの版の記録か。合わなければ読まない。</summary>
            public string? Built { get; set; }
        }

        /// <summary>
        /// 記録を読んで書くまでの順番。版ごとに 1 つ (記録も版ごとなので、別の版の起動を待たせる理由が無い)。
        /// <para>掴めなくても判定は止めない。止まるのは記録を書くことだけ (<see cref="MayWrite"/>)。</para>
        /// </summary>
        private sealed class Turn : IDisposable
        {
            /// <summary>これだけ待って掴めなければ、記録は譲って進む (起動が止まって見えるほうが困る)。</summary>
            private static readonly TimeSpan Waits = TimeSpan.FromSeconds(2);

            private Mutex? _held;

            private Turn(Mutex? held, bool mayWrite)
            {
                _held = held;
                MayWrite = mayWrite;
            }

            /// <summary>記録を書いてよいか。待ちきれなかった (別の起動がいま書いている) ときと、断られただけのときは書かない。</summary>
            public bool MayWrite { get; }

            public static Turn Take(DateOnly built)
            {
                Mutex? gate = null;
                try
                {
                    gate = new Mutex(false, $"PileDesign.trial.{Stamp(built)}");
                    try
                    {
                        if (gate.WaitOne(Waits)) return new Turn(gate, mayWrite: true);
                    }
                    catch (AbandonedMutexException)
                    {
                        // 掴んでいた起動が落ちた。こちらが掴んでいるので、そのまま進む
                        return new Turn(gate, mayWrite: true);
                    }

                    gate.Dispose();
                    return new Turn(null, mayWrite: false);
                }
                catch (Exception e) when (e is IOException
                    or UnauthorizedAccessException
                    or WaitHandleCannotBeOpenedException
                    or NotSupportedException)
                {
                    gate?.Dispose();
                    return new Turn(null, mayWrite: Alone(e));
                }
            }

            public void Dispose()
            {
                if (_held is null) return;
                try { _held.ReleaseMutex(); }
                catch (ApplicationException)
                {
                    // 掴めたときだけここへ来るので起きないが、放すのに失敗したことで起動を止める理由は無い
                }
                _held.Dispose();
                _held = null;
            }
        }
    }
}
