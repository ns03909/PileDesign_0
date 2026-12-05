using System.Collections.Generic;
using System.Linq;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using PileDesign.Models.InputData;

namespace PileDesign.Models.Results
{
    /// <summary>
    /// 群杭沈下解析の結果。
    ///
    /// <b>入力ではない。</b>以前はケース記録が <c>InputModel.PileGroupSettlement</c> の中に
    /// 格納されていたため、
    /// <list type="bullet">
    /// <item>保存ファイルに<b>二重</b>に入った (現在の入力と、解析時のスナップショットの両方)</item>
    /// <item>Undo が入力ごと巻き戻すので、入力を 1 つ直して戻すと沈下の結果まで消えた</item>
    /// <item>スナップショットへ写す処理を別途書く必要があり、写し忘れると結果表示に出なかった</item>
    /// </list>
    /// という不整合が出ていた。結果は 1 つの型に閉じ込め、<b>実体を 1 つだけ</b>持つ。
    ///
    /// <see cref="PileGroupSettlement.Result"/> は現在の入力・解析時のスナップショットの
    /// どちらからも<b>同じインスタンス</b>を指す ([JsonIgnore] なので JSON 往復では複製されない)。
    /// 保存は <c>ProjectData.GroupSettlementResult</c> の節が受け持つ。
    ///
    /// <para><b>解析の実行ごとに固定する。</b>できあがった結果の中身 (ケース記録の並び) は書き換えず、
    /// 解析・結果の破棄のたびに <see cref="With"/> / <see cref="Without"/> で<b>新しい実体</b>を作って差し替える
    /// (差し替えたら MainWindowViewModel.EnsureSettlementResultSharedWithSnapshot でスナップショットにも付け直す)。
    /// 以前は同じ実体のケース記録を足し引きし、Clear で空にしていたので、開いている結果の窓や作りかけの出力が
    /// 持っている結果まで途中で変わった。表示中のケース (<see cref="ActiveCaseIndex"/>) は表示の状態なので書き換えてよい。</para>
    /// </summary>
    public sealed class GroupSettlementResult : BaseModel
    {
        /// <summary>
        /// ケース別の結果。通常 (Steinbrenner 単発) は 1 件、
        /// 基礎梁考慮反復は VL/L1/L2 各 1 件。
        /// </summary>
        public ObservableCollection<GroupSettlementCaseRecord> CaseRecords { get; set; } = [];

        /// <summary>表示中のケース index。-1 = 未選択。</summary>
        public int ActiveCaseIndex { get; set; } = -1;

        /// <summary>
        /// 表示中の LoadingType (<see cref="CaseRecords"/> を絞り込んで表示するため)。
        /// 入力設定の LoadingType (次回解析で使う) とは独立。空文字 = 未指定 (旧データ)。
        /// </summary>
        public string ActiveLoadingType { get; set; } = "";

        /// <summary>結果を持っているか。</summary>
        [JsonIgnore]
        public bool HasResults => CaseRecords != null && CaseRecords.Count > 0;

        /// <summary>表示中のケースの結果。未解析・該当なしは null。</summary>
        [JsonIgnore]
        public GroupSettlementCaseRecord? ActiveRecord =>
            CaseRecords != null && ActiveCaseIndex >= 0 && ActiveCaseIndex < CaseRecords.Count
                ? CaseRecords[ActiveCaseIndex]
                : null;

        /// <summary>表示中のケースの沈下グリッド。無ければ空 (null を返さない)。</summary>
        [JsonIgnore]
        public ObservableCollection<SettlementGridDataItem> ActiveSettlementGridData =>
            ActiveRecord?.SettlementGridData ?? _emptyGrid;

        private readonly ObservableCollection<SettlementGridDataItem> _emptyGrid = [];

        /// <summary>表示中のケースのコンタ格子 X 座標。ケースが無ければ空。</summary>
        [JsonIgnore]
        public List<double> ActiveGridX => ActiveRecord?.GridX ?? _emptyAxis;

        /// <summary>表示中のケースのコンタ格子 Y 座標。ケースが無ければ空。</summary>
        [JsonIgnore]
        public List<double> ActiveGridY => ActiveRecord?.GridY ?? _emptyAxis;

        private static readonly List<double> _emptyAxis = [];

        /// <summary>表示中のケースにおける杭 <paramref name="pileNo"/> の沈下量 [mm]。未解析・該当なしは 0。</summary>
        public double SettlementOf(int pileNo) =>
            ActiveRecord != null && ActiveRecord.PileSettlements_mm.TryGetValue(pileNo, out double s)
                ? s
                : 0.0;

        /// <summary>
        /// ケース記録を差し替えた<b>新しい</b>結果。この結果は書き換えない (実行ごとに固定する)。
        /// </summary>
        public GroupSettlementResult With(IEnumerable<GroupSettlementCaseRecord> records, int activeCaseIndex, string activeLoadingType)
        {
            var list = new ObservableCollection<GroupSettlementCaseRecord>(records.Where(r => r != null));
            return new GroupSettlementResult
            {
                CaseRecords = list,
                ActiveCaseIndex = activeCaseIndex >= 0 && activeCaseIndex < list.Count ? activeCaseIndex : -1,
                ActiveLoadingType = activeLoadingType ?? "",
            };
        }

        /// <summary>
        /// <paramref name="doomed"/> を除いた<b>新しい</b>結果。表示中のケースが残ればそれを表示し、
        /// 消えたら末尾のケース (無ければ未選択) にする。この結果は書き換えない。
        /// </summary>
        public GroupSettlementResult Without(IEnumerable<GroupSettlementCaseRecord> doomed)
        {
            var remove = new HashSet<GroupSettlementCaseRecord>(doomed, ReferenceEqualityComparer.Instance);
            var active = ActiveRecord;
            var kept = (CaseRecords ?? []).Where(r => !remove.Contains(r)).ToList();
            int index = active != null && !remove.Contains(active) ? kept.IndexOf(active) : kept.Count - 1;
            return With(kept, index, ActiveLoadingType);
        }
    }

    /// <summary>
    /// 群杭沈下解析結果のケース別レコード。
    /// 通常 (Steinbrenner 単発) は 1 レコード、基礎梁考慮反復は VL/L1/L2 各 1 レコード。
    ///
    /// 杭は <see cref="PileSettlements_mm"/> のように <c>PileNo</c> で参照し、
    /// <see cref="RectLoads"/> / <see cref="SettlementGridData"/> も生成時に値複製する。
    /// <b>入力モデルのオブジェクトを参照で抱えないこと</b> — 抱えると
    /// <c>ReferenceHandler.Preserve</c> のもとで入力と結果が <c>$ref</c> で絡み合い、
    /// 片方だけ保存・復元できなくなる。
    /// </summary>
    public class GroupSettlementCaseRecord : BaseModel
    {
        public string LoadCaseName { get; set; } = "";

        /// <summary>
        /// どの荷重ケース・組合せの結果か (照合はこれで行う。見出しの文字から読まない)。
        /// 2026-11-05 より前に保存した結果は null で、見出しから読む (<see cref="PileDesign.Models.InputData.SeismicCaseLabels.KeyOf"/>)。
        /// </summary>
        public PileDesign.Models.InputData.ResultCaseIdentity? CaseKey { get; set; }

        /// <summary>
        /// 常時 (VL) の記録か。基礎梁なしの記録は "VL"、基礎梁ありの記録は「矩形荷重 (VL)」「杭軸力 VL」という名前で持つ。
        /// 以前は沈下量の検定が "VL" との完全一致で探しており、基礎梁ありの記録を拾えずに群杭ぶんを 0 として判定していた。
        ///
        /// <para>地震時の記録 (見出しが「L1-1: 」で始まる) は、ケース名の末尾が「 VL」でも常時としない。
        /// 以前は末尾だけを見ていたので、地震時の荷重ケース名を「地震 VL」とすると「L1-1: 地震 VL」が常時と読まれ、
        /// 常時の単杭沈下に地震時の群杭沈下を足して検定していた (2026-11-04 外部レビュー)。</para>
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        public bool IsLongTerm => PileDesign.Models.InputData.SeismicCaseLabels.KeyOf(LoadCaseName, CaseKey).IsLongTerm;

        /// <summary>このレコードを生成した解析タイプ ("任意矩形" / "個別矩形" / "個別十字" / "個別十字（基礎梁反力）" / "個別矩形（基礎梁考慮）")。空文字 = 旧データ。</summary>
        public string LoadingType { get; set; } = "";

        /// <summary>true: 個別矩形（基礎梁考慮）反復解析の結果。false: 通常 Steinbrenner 単発。</summary>
        public bool IsBeamAware { get; set; }

        /// <summary>このケースの (反復後の) 矩形荷重。</summary>
        public ObservableCollection<RectLoad> RectLoads { get; set; } = [];

        /// <summary>このケースの沈下グリッドデータ (コンタ図描画用)。</summary>
        public ObservableCollection<SettlementGridDataItem> SettlementGridData
        {
            get => _settlementGridData;
            set
            {
                _settlementGridData = value ?? [];
            }
        }
        private ObservableCollection<SettlementGridDataItem> _settlementGridData = [];

        /// <summary>
        /// コンタ格子の X 座標 (昇順・重複なし)。<b>この記録の沈下値から毎回作る。</b>
        ///
        /// 以前は入力モデルの <c>PileGroupSettlement.SettlementGridX</c> を読んでいた。
        /// あれは解析が<b>現在の入力</b>に書くもので、解析時のスナップショットには移らない。
        /// そのため沈下だけ再実行したときに軸が古いまま (または空のまま) になり、
        /// コンタが描かれない・点が落ちる、という食い違いが出ていた。
        /// 軸は沈下値そのものから決まる。コレクション内の追加・削除でも古くならないよう毎回引き出す。
        /// </summary>
        [JsonIgnore]
        public List<double> GridX =>
            [.. SettlementGridData.Select(d => d.X).Distinct().OrderBy(v => v)];

        /// <summary>コンタ格子の Y 座標 (昇順・重複なし)。<see cref="GridX"/> と同じ理由でここから引く。</summary>
        [JsonIgnore]
        public List<double> GridY =>
            [.. SettlementGridData.Select(d => d.Y).Distinct().OrderBy(v => v)];

        /// <summary>
        /// 各杭の群杭沈下量 [mm]。Key = PileLayoutDataItem.PileNo。
        /// 基礎梁ありで単杭沈下を含めて解いた記録 (<see cref="IncludesSinglePile"/>) は、再配分後の荷重での群杭沈下の分。
        /// 旧方式の基礎梁ありの記録は、群杭沈下だけのばねで解いた杭頭の沈下。
        /// </summary>
        public Dictionary<int, double> PileSettlements_mm { get; set; } = [];

        /// <summary>
        /// 各杭の単杭沈下量 [mm] (基礎梁ありで、杭頭ばねに単杭沈下を群杭沈下と直列に含めて解いた記録だけ。それ以外は null)。
        /// 再配分後の杭頭荷重で単杭沈下の荷重-沈下曲線から求めた値で、杭の合計の沈下はこれと <see cref="PileSettlements_mm"/> の和。
        ///
        /// <para>2026-12-06 より前の基礎梁ありの記録には無い (null)。それらは群杭沈下だけで杭頭ばねを決めて再配分した結果で、
        /// 検定は柱軸力での単杭沈下を足していた (別々の荷重配分の沈下の和)。null かどうかで旧方式を見分ける。</para>
        /// </summary>
        public Dictionary<int, double>? SinglePileSettlements_mm { get; set; }

        /// <summary>単杭沈下を杭頭ばねに含めて解いた基礎梁ありの記録か (合計の沈下 = 群杭沈下 + この記録の単杭沈下)。</summary>
        [JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        public bool IncludesSinglePile => IsBeamAware && SinglePileSettlements_mm != null;

        /// <summary>単杭沈下を含めずに解いた、以前の版の基礎梁ありの記録か (開いたら「再解析が必要」とする)。</summary>
        [JsonIgnore]
        [Newtonsoft.Json.JsonIgnore]
        public bool IsLegacyBeamAware => IsBeamAware && SinglePileSettlements_mm == null;

        /// <summary>
        /// 杭頭の沈下 [mm] (この記録の解析が求めた杭の沈下)。単杭沈下を含めて解いた基礎梁ありの記録は群杭沈下と単杭沈下の和、
        /// それ以外は <see cref="PileSettlements_mm"/> の値。記録にその杭が無ければ null。
        /// 基礎梁ありの「杭矩形（基礎梁考慮）」の沈下を描く・並べるところが使う (群杭沈下の分だけを描くと単杭沈下が抜ける)。
        /// </summary>
        public double? PileHeadSettlement_mm(int pileNo)
        {
            if (PileSettlements_mm == null || !PileSettlements_mm.TryGetValue(pileNo, out double group)) return null;
            if (!IncludesSinglePile) return group;
            return SinglePileSettlements_mm!.TryGetValue(pileNo, out double single) ? group + single : null;
        }

        /// <summary>
        /// 収束状態が分からない (旧形式のファイルの複製から復元した結果)。
        ///
        /// 旧形式は沈下のコンタと杭ごとの沈下量しか残しておらず、どの解析 (反復したか・収束したか・どの条件か) で
        /// 得た値かを確かめられない。以前は復元のときに <see cref="IsConverged"/> を true にしており、
        /// 計算して収束した結果と見分けがつかなかった。true のとき <see cref="IsConverged"/> は false で、
        /// 表示は「不明」、この結果による沈下の検定は行わない (検定不能)。
        /// </summary>
        public bool IsConvergenceUnknown { get; set; }

        /// <summary>収束状態の表示 (「収束」「未収束」「不明」)。</summary>
        [JsonIgnore]
        public string ConvergenceLabel => IsConvergenceUnknown ? "不明" : IsConverged ? "収束" : "未収束";

        // ── 基礎梁考慮の場合のみ ──
        public bool IsConverged { get; set; }
        public int IterationCount { get; set; }
        public double FinalResidual { get; set; }

        /// <summary>各杭の杭反力 Pi [kN]。</summary>
        public Dictionary<int, double> PileReactions_kN { get; set; } = [];

        /// <summary>各杭の杭頭ばね剛性 ki [kN/m]。</summary>
        public Dictionary<int, double> SpringStiffness { get; set; } = [];

        /// <summary>節点変位 (基礎梁考慮のみ)。</summary>
        public List<FEM.VerticalBeamNodeResult> NodeResults { get; set; } = [];

        /// <summary>梁断面力 (基礎梁考慮のみ)。</summary>
        public List<FEM.VerticalBeamBeamResult> BeamResults { get; set; } = [];

        /// <summary>反復ログ (基礎梁考慮反復のときの履歴。表示は ObservableCollection 化される)。</summary>
        public List<string> IterationLog { get; set; } = [];
    }
}
