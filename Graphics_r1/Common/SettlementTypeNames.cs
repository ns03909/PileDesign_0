using System;
using System.Globalization;
using System.Windows.Data;

namespace PileDesign.Common
{
    /// <summary>
    /// 沈下の結果の種別 (沈下種別・グラフの種類・凡例の題) の画面に出す名前。
    ///
    /// <para>コードの中の値 (「群杭」「基礎梁考慮+群杭」など) は選択の判定に広く使っているので変えず、表示だけを言い換える。
    /// 以前の呼び名は、群杭沈下の解析を「基礎梁なし / 基礎梁あり」と呼ぶようにしたあと、
    /// 「基礎梁考慮+群杭」(単杭の基礎梁考慮 + 群杭の基礎梁なし) が「群杭の基礎梁あり」と読めてしまった。
    /// 単杭か群杭か、どの解析かを名前に入れる (2026-10-09)。</para>
    /// </summary>
    public static class SettlementTypeNames
    {
        /// <summary>
        /// 沈下種別「群杭（基礎梁あり）」: 群杭沈下解析（基礎梁あり）の記録の群杭ぶん (再配分後の杭頭荷重でのスタインブレナー)。
        /// </summary>
        public const string GroupWithBeam = "群杭(基礎梁あり)";

        /// <summary>
        /// 沈下種別「単杭＋群杭（基礎梁あり）」: 群杭沈下解析（基礎梁あり）の杭頭の沈下 (再配分後の荷重での単杭沈下＋群杭沈下)。
        /// 以前の版の解き方の記録は、柱軸力での単杭沈下＋群杭沈下 (検定と同じ組み方)。
        /// </summary>
        public const string SingleGroupWithBeam = "単杭+群杭(基礎梁あり)";

        /// <summary>表示内容のキー (EffectiveSettlementContent): 群杭（基礎梁あり）の沈下部材角。</summary>
        public const string GroupWithBeamAngleContent = GroupWithBeam + "沈下部材角";

        /// <summary>表示内容のキー: 単杭＋群杭（基礎梁あり）の沈下部材角。</summary>
        public const string SingleGroupWithBeamAngleContent = SingleGroupWithBeam + "沈下部材角";

        /// <summary>表示内容のキー: 群杭沈下解析（基礎梁あり）の梁応力 (沈下応力)。</summary>
        public const string SingleGroupWithBeamBeamForceContent = SingleGroupWithBeam + "沈下梁応力";

        /// <summary>
        /// 表示内容のキーが基礎梁の沈下部材角か (単杭・群杭・基礎梁考慮・基礎梁ありのどれでも「…沈下部材角」)。
        /// 描画の振り分けとツールチップが同じ判定を使う (以前はそれぞれに種別の一覧を手で並べていた)。
        /// </summary>
        public static bool IsMemberAngleContent(string? content)
            => content != null && content.EndsWith("沈下部材角", StringComparison.Ordinal);

        /// <summary>沈下種別の選択肢の表示名。</summary>
        public static string Type(string? key) => key switch
        {
            "群杭" => "群杭（基礎梁なし）",
            "単杭+群杭" => "単杭＋群杭（基礎梁なし）",
            "基礎梁考慮" => "単杭（基礎梁考慮）",
            "基礎梁考慮+群杭" => "単杭（基礎梁考慮）＋群杭（基礎梁なし）",
            GroupWithBeam => "群杭（基礎梁あり）",
            SingleGroupWithBeam => "単杭＋群杭（基礎梁あり）",
            _ => key ?? "",
        };

        /// <summary>
        /// 沈下種別が群杭沈下のどちらの記録を使うか。基礎梁ありの記録なら true、基礎梁なしの記録なら false、
        /// 群杭沈下を使わない種別 (単杭・単杭（基礎梁考慮）) は null。
        ///
        /// <para>以前は種別が基礎梁なし・ありを区別せず、群杭沈下はリボンの「群杭沈下」(基礎梁なし / 基礎梁あり) で
        /// 表示中の記録を足していた。基礎梁ありを表示中だと「群杭（基礎梁なし）」の名前で基礎梁ありの記録を描いた。</para>
        /// </summary>
        public static bool? UsesBeamAwareGroup(string? key) => key switch
        {
            "群杭" or "単杭+群杭" or "基礎梁考慮+群杭" => false,
            GroupWithBeam or SingleGroupWithBeam => true,
            _ => null,
        };

        /// <summary>
        /// リボンの「群杭沈下」を基礎梁なし / あり (<paramref name="beamAware"/>) に切り替えたときに、沈下種別を合わせる先。
        /// 切り替えた側の記録を使う種別ならそのまま、反対側の記録を使う種別なら対になる種別、群杭沈下を使わない種別はそのまま。
        /// 「単杭（基礎梁考慮）＋群杭（基礎梁なし）」の基礎梁ありの側は「単杭＋群杭（基礎梁あり）」(基礎梁を考えた杭頭の沈下)。
        /// </summary>
        public static string? CounterpartForRoute(string? key, bool beamAware) => (key, beamAware) switch
        {
            ("群杭", true) => GroupWithBeam,
            ("単杭+群杭" or "基礎梁考慮+群杭", true) => SingleGroupWithBeam,
            (GroupWithBeam, false) => "群杭",
            (SingleGroupWithBeam, false) => "単杭+群杭",
            _ => key,
        };

        /// <summary>グラフの種類の表示名。</summary>
        public static string Graph(string? option) => option switch
        {
            "沈下 群杭" => "沈下 群杭（基礎梁なし）",
            "沈下 単杭+群杭" => "沈下 単杭＋群杭（基礎梁なし）",
            "沈下 基礎梁考慮単杭" => "沈下 単杭（基礎梁考慮）",
            "沈下 基礎梁考慮単杭+群杭" => "沈下 単杭（基礎梁考慮）＋群杭（基礎梁なし）",
            // キーは以前のまま (グラフの選択を残すため)。値は杭頭の沈下 (単杭沈下＋群杭沈下) なので、群杭だけの方と分けて名付ける
            "沈下 杭矩形(基礎梁考慮)" => "沈下 単杭＋群杭（基礎梁あり）",
            GraphGroupWithBeam => "沈下 群杭（基礎梁あり）",
            _ => option ?? "",
        };

        /// <summary>グラフの種類「沈下 群杭（基礎梁あり）」(基礎梁ありの記録の群杭ぶん)。</summary>
        public const string GraphGroupWithBeam = "沈下 群杭(基礎梁あり)";

        // 長いものから照合する (「基礎梁考慮+群杭」を「基礎梁考慮」と、「群杭(基礎梁あり)」を「群杭」と取り違えない)
        private static readonly string[] Prefixes = [SingleGroupWithBeam, GroupWithBeam, "基礎梁考慮+群杭", "単杭+群杭", "基礎梁考慮", "群杭"];

        /// <summary>
        /// 凡例の題 (表示内容のキー: 「基礎梁考慮+群杭沈下」「群杭沈下部材角」「基礎梁考慮反力（地盤）」など) の表示名。
        /// 先頭の種別だけを言い換え、「の」でつなぐ。種別で始まらないもの (単杭沈下など) はそのまま。
        /// </summary>
        public static string Title(string? content)
        {
            if (string.IsNullOrEmpty(content)) return content ?? "";
            foreach (var prefix in Prefixes)
            {
                if (content.StartsWith(prefix, StringComparison.Ordinal) && content.Length > prefix.Length)
                    return Type(prefix) + "の" + content[prefix.Length..];
            }
            return content;
        }
    }

    /// <summary>沈下種別 (ConverterParameter 省略) / グラフの種類 (ConverterParameter="Graph") の表示名にする。</summary>
    public sealed class SettlementTypeDisplayConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => parameter as string == "Graph" ? SettlementTypeNames.Graph(value as string) : SettlementTypeNames.Type(value as string);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
