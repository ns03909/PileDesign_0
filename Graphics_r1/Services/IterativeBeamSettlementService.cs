using PileDesign.FEM;
using PileDesign.Models.InputData;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;

namespace PileDesign.Services
{
    /// <summary>
    /// 個別矩形（基礎梁考慮）モード用の反復沈下解析。
    ///
    /// アルゴリズム (Picard 反復):
    ///   1. Pi 初期 = 杭の柱軸力 (Ppi)
    ///   2. Pi を各杭の支配面積 (一辺=√π·r、円と等価面積) に矩形荷重として作用させ、
    ///      Steinbrenner で各杭位置の群杭沈下 S1i を算出
    ///   3. 単杭沈下解析の荷重-沈下曲線から、杭頭荷重 Pi での単杭沈下 Ssi を求める
    ///   4. 杭頭ばね剛性 ki = Pi / (S1i + Ssi) (群杭沈下と単杭沈下のばねを直列。零除算/負ばね対策あり)
    ///   5. 線形ばね基礎梁モデルを構築 (各杭頭に ki、外部荷重 Ppi を作用)、解いて S2i を取得
    ///   6. |S2 − (S1 + Ss)| / max|S| が許容値以下なら収束、そうでなければ Pi := ki·S2i で 2 へ
    ///
    /// 収束した S2i は杭頭の<b>合計の沈下 (単杭沈下＋群杭沈下)</b>。内訳として、再配分後の荷重での S1i・Ssi も返す。
    ///
    /// <para>2026-12-06 まで、杭頭ばねは群杭沈下だけから決めていた (ki = Pi / S1i)。単杭沈下 (杭自身の沈下) の柔らかさは
    /// 再配分に入らず、検定は「柱軸力での単杭沈下 + 再配分後の群杭沈下」という<b>別々の荷重配分の沈下の和</b>を
    /// 設計値にしていた。単杭沈下の大きい杭ほど荷重が周りへ逃げる効果が入らない。利用者の判断で、
    /// 2 つのばねを直列にして再配分する解き方に改めた。</para>
    ///
    /// VerticalBeamModelling は流用するが、その SpringCurves (単杭沈下（基礎梁考慮）の非線形ばね) は使わず
    /// 各反復で ki を直接 SetKe で書き換える。単杭沈下は単杭沈下量と同じ補間
    /// (<see cref="VerticalLoadTransferMethod.PileTopSettlementAt"/>) で求める。
    /// </summary>
    public class IterativeBeamSettlementResult
    {
        public bool Converged { get; set; }
        public int IterationCount { get; set; }
        public double FinalResidual { get; set; }

        /// <summary>
        /// 解析に失敗した理由 (最初の 1 件)。失敗していなければ null。
        /// 入力が足りず組めない・沈下が数値にならない・釣合いが取れないなど、結果を設計値として使えないもの。
        /// 未収束 (反復の上限に達した) とは別物で、こちらは確定させない。
        /// 判定はこの状態で行う (ログの文字で判定すると、文言を変えたときに静かに外れる)。
        /// </summary>
        public string? Failure { get; set; }

        /// <summary>失敗として記録し、ログにも書く。</summary>
        internal void Fail(string message, string logPrefix = "")
        {
            Failure ??= message;
            Log.Add($"{logPrefix}[ERROR] {message}");
        }

        /// <summary>各反復の概要ログ (人間可読)。</summary>
        public List<string> Log { get; set; } = [];

        /// <summary>収束時の杭頭反力 Pi (kN)。Key = PileLayoutDataItem.PileNo</summary>
        public Dictionary<int, double> PileReactions { get; set; } = [];

        /// <summary>収束時の杭頭ばね剛性 ki (kN/m)。Key = PileNo</summary>
        public Dictionary<int, double> SpringStiffness { get; set; } = [];

        /// <summary>収束時の Steinbrenner 沈下 S1i (m)。群杭沈下の分 (再配分後の荷重で)。Key = PileNo</summary>
        public Dictionary<int, double> SteinbrennerSettlement { get; set; } = [];

        /// <summary>収束時の単杭沈下 Ssi (m)。再配分後の杭頭荷重 Pi で荷重-沈下曲線から求めた値。Key = PileNo</summary>
        public Dictionary<int, double> SinglePileSettlement { get; set; } = [];

        /// <summary>収束時の基礎梁モデル沈下 S2i (m)。単杭沈下＋群杭沈下の合計。Key = PileNo (実用上の最終沈下)</summary>
        public Dictionary<int, double> BeamSettlement { get; set; } = [];

        /// <summary>収束後の矩形荷重 (確定 QA = Pi、Linked付き)。Steinbrenner グリッド描画に流用可。</summary>
        public ObservableCollection<RectLoad> ConvergedRectLoads { get; set; } = [];

        /// <summary>収束時の各節点の変位 (Uz mm, Rx/Ry rad)。GroundNode-* は除外。</summary>
        public List<FEM.VerticalBeamNodeResult> NodeResults { get; set; } = [];

        /// <summary>収束時の各梁要素の断面力 (I 端・J 端)。</summary>
        public List<FEM.VerticalBeamBeamResult> BeamResults { get; set; } = [];
    }

    public static class IterativeBeamSettlementService
    {
        /// <summary>
        /// 同じ杭に紐付く矩形が複数あるときの理由 (杭番号と、それぞれの寸法・荷重)。なければ null。
        /// 基礎梁ありの解析は杭 1 本に矩形 1 つで荷重を与える。
        /// </summary>
        internal static string? DescribeDuplicatePileRects(IEnumerable<RectLoad>? rects)
        {
            var groups = (rects ?? [])
                .Where(r => r != null && r.LinkedPileNo > 0)
                .GroupBy(r => r.LinkedPileNo)
                .Where(g => g.Count() > 1)
                .OrderBy(g => g.Key)
                .ToList();
            if (groups.Count == 0) return null;
            var lines = new List<string> { "同じ杭に紐付く矩形荷重が複数あります。基礎梁ありの解析は杭 1 本に矩形 1 つで荷重を与えるので、解析できません。" };
            foreach (var g in groups.Take(5))
                lines.Add($"・杭No.{g.Key}: " + string.Join(" / ", g.Select(r => $"{r.DX:F3}×{r.DY:F3} m・{r.QA:F1} kN")));
            if (groups.Count > 5) lines.Add($"・ほか {groups.Count - 5} 本");
            lines.Add("");
            lines.Add("余分な矩形を削除するか、群杭沈下ウィンドウの「荷重条件」タブで「杭ごとの矩形を作り直す」を押してください。");
            return string.Join("\n", lines);
        }

        /// <summary>
        /// 単杭沈下の荷重-沈下曲線 (2 点以上) が無い杭があれば、その理由。全杭にあれば null。
        /// 杭頭ばねに単杭沈下を群杭沈下と直列に入れるので、単杭沈下解析を先に済ませておく必要がある。
        /// 解析画面が実行前に、解析本体が解く前に同じものを見る。
        /// </summary>
        public static string? DescribeMissingSinglePileCurves(InputModel inputModel, IEnumerable<PileLayoutDataItem> piles)
        {
            var missing = piles.Where(p => (p.SoilPileAt(inputModel)?.LoadDisplacements?.Count ?? 0) < 2)
                .Select(p => p.PileNo).OrderBy(n => n).ToList();
            if (missing.Count == 0) return null;
            return $"単杭沈下の結果 (荷重-沈下曲線) がない杭があります (杭No.{string.Join(", ", missing.Take(20))}{(missing.Count > 20 ? " ほか" : "")})。"
                + "群杭沈下解析（基礎梁あり）は単杭沈下を杭頭ばねに含めて荷重を再配分するので、単杭沈下解析を先に実行してください。";
        }

        /// <summary>釣合いの相対誤差の許容値。線形の連立方程式を解き切っていれば丸め誤差の大きさに収まる。</summary>
        internal const double EquilibriumTolerance = 1e-6;

        /// <summary>
        /// 杭頭の荷重と杭のばねの反力の釣合い (鉛直力の合計、杭の重心まわりの X・Y 軸のモーメント) を確かめる。
        /// 釣り合っていなければ理由を返す。荷重のある杭にばね剛性か梁側の沈下が無いときは確かめられないので null
        /// (矩形寸法・接合節点の欠けは別に知らせている)。
        /// </summary>
        internal static string? CheckEquilibrium(
            IReadOnlyList<PileLayoutDataItem> piles, IReadOnlyDictionary<int, double> loads,
            IReadOnlyDictionary<int, double> springK, IReadOnlyDictionary<int, double> beamSettlement)
        {
            var rows = new List<(double X, double Y, double P, double R)>();
            foreach (var pile in piles)
            {
                double p = loads.TryGetValue(pile.PileNo, out double v) ? v : 0.0;
                bool hasK = springK.TryGetValue(pile.PileNo, out double k);
                bool hasS = beamSettlement.TryGetValue(pile.PileNo, out double s);
                if (!hasK || !hasS)
                {
                    if (p != 0.0) return null;
                    continue;
                }
                rows.Add((pile.Point3D.X, pile.Point3D.Y, p, k * s));
            }
            double sumP = rows.Sum(r => r.P);
            double scaleP = rows.Sum(r => Math.Abs(r.P));
            if (rows.Count == 0 || scaleP <= 0) return null;

            double cx = rows.Sum(r => r.X) / rows.Count, cy = rows.Sum(r => r.Y) / rows.Count;
            double arm = Math.Max(1.0, rows.Max(r => Math.Max(Math.Abs(r.X - cx), Math.Abs(r.Y - cy))));
            double sumR = rows.Sum(r => r.R);
            double force = Math.Abs(sumR - sumP) / scaleP;
            double momentX = Math.Abs(rows.Sum(r => (r.Y - cy) * (r.R - r.P))) / (scaleP * arm);
            double momentY = Math.Abs(rows.Sum(r => (r.X - cx) * (r.R - r.P))) / (scaleP * arm);
            if (!(force <= EquilibriumTolerance) || !(momentX <= EquilibriumTolerance) || !(momentY <= EquilibriumTolerance))
                return $"杭頭の荷重と杭の反力が釣り合っていません (荷重の合計 {sumP:F1} kN、反力の合計 {sumR:F1} kN、"
                    + $"相対誤差 力 {force:E2}・モーメント {Math.Max(momentX, momentY):E2})。";
            return null;
        }

        /// <summary>
        /// 個別矩形（基礎梁考慮）の反復沈下解析を実行する。
        /// </summary>
        /// <param name="inputModel">入力モデル (杭配置・基礎梁・群杭沈下用土層が必須)</param>
        /// <param name="initialPpi">各杭の柱軸力 Ppi (kN, 正=圧縮)。Key = PileLayoutDataItem.PileNo</param>
        /// <param name="caseLabel">荷重ケースラベル (ログ用、例: "VL", "L1-1: …")</param>
        /// <param name="maxIter">最大反復回数</param>
        /// <param name="tol">収束許容誤差 (= max|ΔS| / max|S|)</param>
        /// <param name="kMin">ばね剛性の下限 (kN/m)。Pi/S1 が負・微小になるときの保護</param>
        /// <param name="kMax">ばね剛性の上限 (kN/m)。S1≈0 のときの暴走防止</param>
        /// <param name="cancellationToken">取り消し。反復ごとに確かめ、取り消されたら OperationCanceledException を投げる
        /// (以前は渡されておらず、画面で取り消しても始まった反復は最後まで回った)。</param>
        public static IterativeBeamSettlementResult Run(
            InputModel inputModel,
            Dictionary<int, double> initialPpi,
            string caseLabel = "",
            int maxIter = 30,
            double tol = 1e-3,
            double kMin = 1e3,
            double kMax = 1e10,
            System.Threading.CancellationToken cancellationToken = default)
        {
            var result = new IterativeBeamSettlementResult();
            var piles = inputModel.PileLayoutItems;
            var soilPiles = inputModel.ElementDivision?.SoilPiles;
            var pgs = inputModel.PileGroupSettlement;

            if (piles == null || piles.Count == 0)
            {
                result.Fail("杭配置がありません。");
                return result;
            }
            if (soilPiles == null || soilPiles.Count == 0)
            {
                result.Fail("地盤・杭・レベルセットがありません。");
                return result;
            }
            if (pgs?.SettlementSoilLayers == null || pgs.SettlementSoilLayers.Count == 0)
            {
                result.Fail("群杭沈下用土層がありません。");
                return result;
            }
            var layerProblems = Steinnbrener.DescribeLayerProblems(pgs.SettlementSoilLayers);
            if (layerProblems.Count > 0)
            {
                foreach (var problem in layerProblems) result.Fail(problem);
                return result;
            }
            // 荷重面より上の土層を除いた、解析に使う土層 (基礎梁なしの解析と同じ切り詰め)
            var effectiveLayers = PileGroupSettlement.GetEffectiveLayersForAnalysis(
                pgs.SoilLayersTopAltitude, pgs.LoadingPlaneAltitude, pgs.SettlementSoilLayers);

            if (inputModel.FoundationBeamInput?.Beams == null || inputModel.FoundationBeamInput.Beams.Count == 0)
            {
                result.Fail("基礎梁が定義されていません。");
                return result;
            }

            // 同じ杭に紐付く矩形が複数あると、荷重は合算するのに寸法は 1 つしか使えない (入力した荷重分布にならない)。
            // 以前は先頭の矩形の寸法を黙って使っていた。画面でも実行前に止めているが、ここでも受け付けない
            if (DescribeDuplicatePileRects(pgs.RectLoads) is { } duplicate)
            {
                result.Fail(duplicate);
                return result;
            }

            // 各杭の矩形寸法 (DX/DY 半値) を事前計算。
            // 優先順位:
            //  (1) 既存 RectLoad に LinkedPileNo が一致するエントリがあれば、その DX/DY を採用 (ユーザー編集を尊重)
            //  (2) なければ SoilPile の荷重面等価径 (未入力なら杭先端径) から (一辺=√π·r) で正方形として算出
            // どちらも取得不可の杭はスキップ。
            var halfDx = new Dictionary<int, double>();
            var halfDy = new Dictionary<int, double>();
            var existingByPile = (pgs.RectLoads ?? new System.Collections.ObjectModel.ObservableCollection<RectLoad>())
                .Where(r => r.LinkedPileNo > 0)
                .GroupBy(r => r.LinkedPileNo)
                .ToDictionary(g => g.Key, g => g.First());
            foreach (var pile in piles)
            {
                if (existingByPile.TryGetValue(pile.PileNo, out var existing)
                    && existing.DX > 0 && existing.DY > 0)
                {
                    halfDx[pile.PileNo] = existing.DX * 0.5;
                    halfDy[pile.PileNo] = existing.DY * 0.5;
                    continue;
                }
                int sIdx = pile.SoilPileAltNo - 1;
                if (sIdx < 0 || sIdx >= soilPiles.Count) continue;
                double radius = soilPiles[sIdx].EffectiveGroupPileLoadDia * 0.5;
                if (radius <= 0)
                {
                    result.Log.Add($"[WARN] 杭No.{pile.PileNo}: 矩形寸法が取得できません (矩形荷重も、荷重面等価径・杭先端径もありません)。スキップ");
                    continue;
                }
                double side = Math.Sqrt(Math.PI) * radius;
                halfDx[pile.PileNo] = side * 0.5;
                halfDy[pile.PileNo] = side * 0.5;
            }
            if (halfDx.Count == 0)
            {
                result.Fail("全杭で矩形寸法が取得できません。荷重条件タブの「杭ごとの矩形を作り直す」で杭矩形を作ってください。");
                return result;
            }

            // 単杭沈下の荷重-沈下曲線 (杭頭ばねに群杭沈下と直列に入れる)。無い杭があれば解かない。
            // 群杭沈下だけで解くと、単杭沈下の大きい杭から荷重が逃げる効果が入らない (利用者の判断で、代わりに解くことはしない)
            if (DescribeMissingSinglePileCurves(inputModel, piles.Where(p => halfDx.ContainsKey(p.PileNo))) is { } missingCurves)
            {
                result.Fail(missingCurves);
                return result;
            }
            var singleCurves = piles.Where(p => halfDx.ContainsKey(p.PileNo))
                .ToDictionary(p => p.PileNo, p => p.SoilPileAt(inputModel)!.LoadDisplacements);

            // 初期 Pi = Ppi (柱軸力)。Ppi に存在しない杭は 0 として扱う。
            var Pi = piles.ToDictionary(p => p.PileNo,
                                       p => initialPpi.TryGetValue(p.PileNo, out double v) ? v : 0.0);
            var S1 = new Dictionary<int, double>();
            var Ss = new Dictionary<int, double>();
            var S2 = new Dictionary<int, double>();
            var ki = new Dictionary<int, double>();

            // VerticalBeamModelling は pile.No を節点名と ConnectionNodes/PileSpringMap の鍵に使うため、
            // 重複や 0 があると全杭が同一ノードに縮退する。以前はここで入力の杭番号を 1〜N に書き換えていたが、
            // 画面の番号が知らないうちに変わり、失敗しても変わったまま残った。書き換えずに止める。
            if (VerticalBeamModelling.DescribeBadPileNumbers(piles) is { } badNumbers)
            {
                result.Fail(badNumbers);
                return result;
            }

            // FEM モデル構築 (SpringCurves 不要 — kz0 は後段で直接書き換える)
            VerticalBeamModelling modelling;
            AnaModel anaModel;
            try
            {
                modelling = new VerticalBeamModelling(inputModel);
                anaModel = modelling.BuildAnaModel();
            }
            catch (Exception ex)
            {
                result.Fail($"FEM モデル構築失敗: {ex.Message}");
                return result;
            }

            string header = string.IsNullOrEmpty(caseLabel)
                ? "群杭沈下解析（基礎梁あり）"
                : $"群杭沈下解析（基礎梁あり） [{caseLabel}]";
            result.Log.Add(header);
            result.Log.Add($"  杭本数 = {piles.Count}, 基礎梁本数 = {inputModel.FoundationBeamInput.Beams.Count}");
            result.Log.Add($"  最大反復 = {maxIter}, 収束許容 = {tol:E2}, ばね剛性レンジ = [{kMin:E2}, {kMax:E2}] kN/m");
            double sumPpiInit = Pi.Values.Sum();
            result.Log.Add($"  Σ Ppi = {sumPpiInit:N1} kN");
            if (Math.Abs(sumPpiInit) < 1e-9)
            {
                result.Log.Add($"  [WARN] このケースは柱荷重 Σ Ppi = 0 です。");
                result.Log.Add($"         結果はすべて 0 になりますが、計算は完了扱いとします。");
            }
            result.Log.Add("");

            int iter = 0;
            double residual = double.PositiveInfinity;

            for (iter = 1; iter <= maxIter; iter++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // 1. 矩形荷重 (Pi を QA とする) を生成
                var rectLoads = new ObservableCollection<RectLoad>();
                foreach (var pile in piles)
                {
                    if (!halfDx.TryGetValue(pile.PileNo, out double hx)) continue;
                    if (!halfDy.TryGetValue(pile.PileNo, out double hy)) continue;
                    rectLoads.Add(new RectLoad
                    {
                        X1 = pile.Point3D.X - hx,
                        X2 = pile.Point3D.X + hx,
                        Y1 = pile.Point3D.Y - hy,
                        Y2 = pile.Point3D.Y + hy,
                        QA = Pi[pile.PileNo],
                        LinkedPileNo = pile.PileNo
                    });
                }

                // 2. Steinbrenner で各杭位置の沈下 S1
                //    荷重面より上の土層は除く (基礎梁なしの解析と同じ)。以前は除いておらず、荷重面が土層の上端より
                //    下にあると、荷重面より上の土層まで沈下に数えていた (荷重面Z は図にしか効いていなかった)
                S1.Clear();
                foreach (var pile in piles)
                {
                    if (!halfDx.ContainsKey(pile.PileNo)) continue;
                    var pt = new Point(pile.Point3D.X, pile.Point3D.Y);
                    S1[pile.PileNo] = Steinnbrener.CalcSettlement(pt, rectLoads, effectiveLayers);
                }

                // 3. 杭頭荷重 Pi での単杭沈下 Ss (荷重-沈下曲線。単杭沈下量と同じ補間)。
                //    押込みでない杭 (Pi ≦ 0) は単杭沈下を持たない (ばねは下で上限にする。群杭沈下だけのときと同じ扱い)。
                //    荷重が曲線の最大荷重を超えたら解かない: 曲線の端の沈下量で止まるので、その杭が実際より硬く見えて
                //    荷重を集め、ほかの杭の荷重も沈下も実際と違ってくる (利用者の判断で、このケースは失敗にする)
                Ss.Clear();
                string? beyond = null;
                foreach (var pile in piles)
                {
                    if (!singleCurves.TryGetValue(pile.PileNo, out var curve)) continue;
                    double p = Pi[pile.PileNo];
                    if (!(p > 0)) { Ss[pile.PileNo] = 0.0; continue; }
                    double? s = VerticalLoadTransferMethod.PileTopSettlementAt(curve, p, out bool above);
                    if (above)
                    {
                        double max = curve.Where(ld => double.IsFinite(ld.PileTopLoad)).Select(ld => ld.PileTopLoad).DefaultIfEmpty(double.NaN).Max();
                        beyond ??= $"杭No.{pile.PileNo} の杭頭荷重 {p:N0} kN が、単杭沈下の荷重-沈下曲線の範囲 (最大 {max:N0} kN) を超えました。"
                            + "曲線の端の沈下量では、その杭が実際より硬く見えて荷重を集めるため、このケースは解けません "
                            + "(単杭沈下解析の荷重の範囲を広げるか、杭の諸元・荷重を見直してください)。";
                        continue;
                    }
                    Ss[pile.PileNo] = s ?? double.NaN;   // 求められなければ NaN (下の有限の検査で止める)
                }
                if (beyond != null)
                {
                    residual = double.NaN;
                    result.Fail(beyond, $"  iter {iter,3}: ");
                    break;
                }

                // 4. ki = Pi / (S1 + Ss) (群杭沈下と単杭沈下のばねを直列。零除算・負ばね対策のクランプ)
                ki.Clear();
                foreach (var pile in piles)
                {
                    if (!S1.TryGetValue(pile.PileNo, out double si)) continue;
                    double total = si + (Ss.TryGetValue(pile.PileNo, out double ss) ? ss : 0.0);
                    double k;
                    if (total > 1e-9 && Pi[pile.PileNo] > 0)
                        k = Pi[pile.PileNo] / total;
                    else
                        k = kMax;
                    k = Math.Max(kMin, Math.Min(kMax, k));
                    ki[pile.PileNo] = k;
                }

                // 5. 線形ばね基礎梁モデルで Ppi を作用 → S2
                anaModel.InitializeStates();

                // ばね K を ki で上書き
                foreach (var pile in piles)
                {
                    if (!ki.TryGetValue(pile.PileNo, out double k)) continue;
                    // modelling は pile.No (InputNode 由来 runtime 番号) で辞書化されている
                    if (modelling.PileSpringMap.TryGetValue(pile.No, out var spring))
                    {
                        spring.SetKe(0, 0, k, 0, 0, 0, true);   // KeTan
                        spring.SetKe(0, 0, k, 0, 0, 0, false);  // KeSec
                    }
                }

                // 杭頭節点に Ppi を集中荷重として作用 (下向き = -Z)。
                // SolveDisp は VectorR (= VectorR + VectorDF を SetR で取得) を右辺として解くため、
                // IncrementalLoad と CumulativedLoad の両方を -pp でセットする必要がある。
                // (InitializeStates は CumulativedLoad/IncrementalLoad をクリアしないが、
                //  SetCumulativeLoad/SetIncrementalLoad は上書きセットなので反復で重複加算しない)
                foreach (var pile in piles)
                {
                    if (!modelling.ConnectionNodes.TryGetValue(pile.No, out var connNode)) continue;
                    double pp = initialPpi.TryGetValue(pile.PileNo, out double v) ? v : 0.0;
                    var loadVec = new NodeLoad(0, 0, -pp, 0, 0, 0);
                    connNode.SetIncrementalLoad(loadVec);
                    connNode.SetCumulativeLoad(loadVec);
                }

                anaModel.MapOnVectorDF();   // VectorDF = -pp from IncrementalLoad
                anaModel.MapOnVectorF();    // VectorF = -pp from CumulativedLoad

                // 残差ベクトル R = F - F_int を計算 (SolveDisp は K · Δu = R を解く)
                anaModel.InitializeNormsqR_onNormsqFint();
                anaModel.SetR();

                // 線形ソルブ。1 回で解き切るので、非線形の反復向けの変位増分の頭打ちは掛けない (掛けると力が釣り合わない)
                anaModel.MapOnKtanMat();
                Solver.SolveDisp(anaModel, 1.0, limitIncrement: false);

                // 梁・ばねの内部力 (節点変位から再計算) を更新
                foreach (var beam in anaModel.Beams)
                    beam.SetBeamDispAndForce();
                foreach (var spring in anaModel.HorizontalSoilSprings)
                    spring.SetBeamDispAndForce();

                // 6. 各杭頭の S2 を取得 (下向き正、modelling は pile.No キー)
                S2.Clear();
                foreach (var pile in piles)
                {
                    if (!modelling.ConnectionNodes.TryGetValue(pile.No, out var connNode)) continue;
                    S2[pile.PileNo] = -connNode.CumulativeDisp.Uz;
                }

                // 7. 収束判定 (max|ΔS| / max|S|)。地盤側の沈下は群杭沈下と単杭沈下の和 (直列のばねの変位)
                // 沈下が有限でない杭があれば判定しない。Max は NaN を無視し、比較 (d > maxDiff) も NaN では偽になるので、
                // 以前は全杭が NaN だと残差 0 で「収束」、一部が NaN だとその杭を抜いて収束を判定し得た
                var nonFinite = S1.Where(kv => !double.IsFinite(kv.Value)).Select(kv => kv.Key)
                    .Concat(Ss.Where(kv => !double.IsFinite(kv.Value)).Select(kv => kv.Key))
                    .Concat(S2.Where(kv => !double.IsFinite(kv.Value)).Select(kv => kv.Key))
                    .Distinct().OrderBy(n => n).ToList();
                if (nonFinite.Count > 0)
                {
                    residual = double.NaN;
                    result.Fail($"沈下が数値になりませんでした (杭No.{string.Join(", ", nonFinite)})。"
                        + "収束を判定できません。", $"  iter {iter,3}: ");
                    break;
                }
                double GroundSide(int pileNo) => S1[pileNo] + (Ss.TryGetValue(pileNo, out double ss) ? ss : 0.0);
                double maxS1 = S1.Keys.Select(n => Math.Abs(GroundSide(n))).DefaultIfEmpty(0).Max();
                double maxS2 = S2.Values.DefaultIfEmpty(0).Max(s => Math.Abs(s));
                double maxAbs = Math.Max(maxS1, maxS2);
                double maxDiff = 0;
                int compared = 0;
                foreach (var pile in piles)
                {
                    if (!S1.ContainsKey(pile.PileNo) || !S2.ContainsKey(pile.PileNo)) continue;
                    compared++;
                    double d = Math.Abs(S2[pile.PileNo] - GroundSide(pile.PileNo));
                    if (d > maxDiff) maxDiff = d;
                }
                // 比べられた杭が 1 本も無ければ、差が 0 なのではなく比べていない。収束とは言えないので打ち切る。
                // 以前は差 0 → 残差 0 となり、何も比べずに「収束」と判定し得た
                if (compared == 0)
                {
                    residual = double.NaN;
                    result.Fail("地盤側 (S1) と梁側 (S2) の沈下を比べられる杭がありません "
                        + "(矩形寸法か、基礎梁との接合節点が無い)。収束を判定できません。", $"  iter {iter,3}: ");
                    break;
                }
                residual = maxAbs > 1e-12 ? maxDiff / maxAbs : 0.0;

                // 力とモーメントの釣合い: 杭頭に作用させた荷重 Ppi と、杭のばねの反力 ki·S2 が釣り合っていること。
                // 沈下の一致 (S1 ≈ S2) だけでは、梁側の解が釣り合っていなくても収束と判定してしまう
                // (以前は線形ソルブに変位の頭打ちが掛かり、荷重 10 倍でも反力の合計が変わらないまま「収束」していた)
                string? imbalance = CheckEquilibrium(piles, initialPpi, ki, S2);
                if (imbalance != null)
                {
                    residual = double.NaN;
                    result.Fail($"{imbalance} 収束とは判定しません。", $"  iter {iter,3}: ");
                    break;
                }

                double avgS1mm = S1.Values.DefaultIfEmpty(0).Average() * 1000.0;
                double avgSsmm = Ss.Values.DefaultIfEmpty(0).Average() * 1000.0;
                double avgS2mm = S2.Values.DefaultIfEmpty(0).Average() * 1000.0;
                result.Log.Add(
                    $"  iter {iter,3}: avg S1(群杭) = {avgS1mm,8:F3} mm,  avg Ss(単杭) = {avgSsmm,8:F3} mm,  avg S2 = {avgS2mm,8:F3} mm,  " +
                    $"max ΔS = {maxDiff * 1000.0,8:F4} mm,  residual = {residual:E3}");

                if (residual < tol)
                {
                    result.Converged = true;
                    break;
                }

                // 反復の上限に達したら Pi を更新しない。更新すると、返す矩形荷重 (Pi) だけが次の回の値になり、
                // 返す沈下量 S1・S2・残差・ばね ki (この回の値) と食い違う (以前はそうなっていた)
                if (iter == maxIter) break;

                // 次ステップの Pi = ki · S2
                foreach (var pile in piles)
                {
                    if (ki.TryGetValue(pile.PileNo, out double k) && S2.TryGetValue(pile.PileNo, out double s2))
                        Pi[pile.PileNo] = k * s2;
                }
            }

            result.IterationCount = Math.Min(iter, maxIter);
            result.FinalResidual = residual;
            result.PileReactions = new Dictionary<int, double>(Pi);
            result.SpringStiffness = new Dictionary<int, double>(ki);
            result.SteinbrennerSettlement = new Dictionary<int, double>(S1);
            result.SinglePileSettlement = new Dictionary<int, double>(Ss);
            result.BeamSettlement = new Dictionary<int, double>(S2);

            // 節点変位 (GroundNode-* は除外)
            foreach (var node in anaModel.Nodes)
            {
                if (FEM.FemNodeNaming.IsGround(node.Name)) continue;
                result.NodeResults.Add(new FEM.VerticalBeamNodeResult(
                    node.Name, node.Coord.X, node.Coord.Y, node.Coord.Z,
                    node.CumulativeDisp.Uz * 1000.0,
                    node.CumulativeDisp.Rx,
                    node.CumulativeDisp.Ry));
            }

            // 梁断面力
            foreach (var beam in anaModel.Beams)
            {
                result.BeamResults.Add(new FEM.VerticalBeamBeamResult(beam.Name, beam.CumulativeForce));
            }

            // 収束後 RectLoads (確定 Pi=QA、Linked付き) を返す
            foreach (var pile in piles)
            {
                if (!halfDx.TryGetValue(pile.PileNo, out double hx)) continue;
                if (!halfDy.TryGetValue(pile.PileNo, out double hy)) continue;
                result.ConvergedRectLoads.Add(new RectLoad
                {
                    X1 = pile.Point3D.X - hx,
                    X2 = pile.Point3D.X + hx,
                    Y1 = pile.Point3D.Y - hy,
                    Y2 = pile.Point3D.Y + hy,
                    QA = Pi.TryGetValue(pile.PileNo, out double qa) ? qa : 0.0,
                    LinkedPileNo = pile.PileNo
                });
            }

            result.Log.Add("");
            if (result.Converged)
                result.Log.Add($"--> 反復 {result.IterationCount} 回で収束 (残差 = {residual:E3} < {tol:E2})");
            else
                result.Log.Add($"--> 最大反復 {maxIter} に達したが未収束 (残差 = {residual:E3})");

            double sumPi = Pi.Values.Sum();
            double sumPpi = initialPpi.Values.Sum();
            result.Log.Add($"    平衡確認: Σ Pi (杭反力) = {sumPi:N1} kN, Σ Ppi (柱荷重) = {sumPpi:N1} kN, 差 = {sumPi - sumPpi:N1} kN");

            return result;
        }
    }
}
