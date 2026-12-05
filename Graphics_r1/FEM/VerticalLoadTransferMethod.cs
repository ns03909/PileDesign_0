using MathNet.Numerics.LinearAlgebra;
using PileDesign.Models;
using PileDesign.Models.InputData;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace PileDesign.FEM
{
    /// <summary>
    /// 杭の鉛直荷重伝達解析を行うクラス
    /// </summary>
    public class VerticalLoadTransferMethod : BaseModel
    {

        #region Fields

        private readonly InputModel _inputModel;
        public InputModel InputModel => _inputModel;

        //private readonly InputModel inputModel = InputModel.Instance;
        private readonly SoilPile soilPile;
        private readonly int pileNodesCount;
        private readonly int nodesCount;

        // 杭先端 Rp-Sp 曲線のパラメータ。解析対象の SoilPile が属する杭体の値を使う。
        // 同じ式に渡す dp (= soilPile.Dp) / rpu (= soilPile.SettleRpu) も同じ杭体由来なので、
        // ここだけ別の杭体を見ると先端沈下曲線が整合しない。
        // (旧実装は InputModel.PileBodies[^1] と最終要素固定で、杭体が複数あると誤った値を使っていた)
        private double SettleAlpha => soilPile.PileBodyInput?.SettleAlpha ?? 0.3;
        private double SettleN => soilPile.PileBodyInput?.SettleN ?? 2.0;

        private Vector<double> VectorX;   // 杭体節点の鉛直変位
        private readonly Vector<double> VectorRz;  // 杭体節点の鉛直反力

        private readonly Matrix<double> MatrixK;

        // 状態ベクトル
        private Vector<double> VectorR;  // 残留荷重
        private Vector<double> VectorDF;  // 荷重増分ベクトル
        private Vector<double> VectorF;  // 荷重ベクトル

        private Vector<double> VectorX0;  // 初期変位
        private Vector<double> VectorF0;  // 初期荷重
        private Vector<double> VectorRz0;  // 初期反力

        private double prevF0 = 0.0;
        //private double prevPrevF0 = 0.0;

        private readonly double Tolerance = Math.Pow(10, -6);

        /// <summary>
        /// 解析中に静かに起きたこと (収束基準を緩めて受理した・初期状態が収束しなかった・
        /// 軸力が荷重-沈下曲線の範囲外) を、利用者に見せる文で持つ。
        /// 2026-09-19 まで Trace かログにしか出ておらず、曲線の精度が落ちていても
        /// 沈下量がそのまま検定・計算書へ流れていた。数値は変えない (表示だけ)。
        /// </summary>
        public List<string> Warnings { get; } = [];

        // 緩めて受理した荷重段階の数と、そのときの残差/許容値の最大比 (Warnings の 1 行に集約する)
        private int _relaxedAcceptCount;
        private double _relaxedAcceptWorstRatio;
        private double PileWeight;
        private double FricpMax;
        private double FricmMax;
        private readonly List<double> RzToes = [];

        private List<double> ForcedSoilDispList = [];

        private List<double> Weights { get; set; } = [];
        private List<double> BeamStiffnesses { get; set; }

        private List<Vector<double>> _fs = [];
        public List<Vector<double>> Fs
        {
            get => _fs;
            set => SetProperty(ref _fs, value);
        }

        private List<Vector<double>> _ds = [];
        public List<Vector<double>> Ds
        {
            get => _ds;
            set => SetProperty(ref _ds, value);
        }

        private List<Vector<double>> _rs = [];
        public List<Vector<double>> Rs
        {
            get => _rs;
            set => SetProperty(ref _rs, value);
        }

        private readonly List<Vector<double>> FsLimit = [];
        private readonly List<Vector<double>> RsLimit = [];
        private readonly List<Vector<double>> DsLimit = [];
        private readonly List<double> RzToesLimit = [];

        public class LoadDisplacement : BaseModel
        {
            private double _f0s;
            public double F0s
            {
                get => _f0s;
                set => SetProperty(ref _f0s, value);
            }

            private double _d0s;
            public double D0s
            {
                get => _d0s;
                set => SetProperty(ref _d0s, value);
            }

            private double _dns;
            public double Dns
            {
                get => _dns;
                set => SetProperty(ref _dns, value);
            }

            private double _dD0s;
            public double DD0s
            {
                get => _dD0s;
                set => SetProperty(ref _dD0s, value);
            }

            private double _dDns;
            public double DDns
            {
                get => _dDns;
                set => SetProperty(ref _dDns, value);
            }

            private double _pileTopLoad;
            public double PileTopLoad
            {
                get => _pileTopLoad;
                set => SetProperty(ref _pileTopLoad, value);
            }

            private double _rzToe;
            public double RzToe
            {
                get => _rzToe;
                set => SetProperty(ref _rzToe, value);
            }

            private double _weight;
            public double Weight
            {
                get => _weight;
                set => SetProperty(ref _weight, value);
            }

            private double _rzCircum;
            public double RzCircum
            {
                get => _rzCircum;
                set => SetProperty(ref _rzCircum, value);
            }

            private string _note = string.Empty;
            public string Note
            {
                get => _note;
                set => SetProperty(ref _note, value);
            }
        }

        #endregion

        //private ObservableCollection<LoadDisplacement> _loadDisplacements = [];
        //public ObservableCollection<LoadDisplacement> LoadDisplacements
        //{
        //    get => _loadDisplacements;
        //    set => SetProperty(ref _loadDisplacements, value);
        //}

        //private ObservableCollection<LoadDisplacement> _loadDisplacementsLimit = [];
        //public ObservableCollection<LoadDisplacement> LoadDisplacementsLimit
        //{
        //    get => _loadDisplacementsLimit;
        //    set => SetProperty(ref _loadDisplacementsLimit, value);
        //}
        #region Properties

        public ObservableCollection<LoadDisplacement> LoadDisplacements { get; } = [];
        public ObservableCollection<LoadDisplacement> LoadDisplacementsLimit { get; } = [];

        #endregion

        #region Constructor & Initialization

        // コンストラクタ
        public VerticalLoadTransferMethod(InputModel inputModel, SoilPile _soilPile)
        {
            _inputModel = inputModel ?? throw new ArgumentNullException(nameof(inputModel));
            this.soilPile = _soilPile;
            pileNodesCount = soilPile.PileCircumVerticals.Count + 1;
            nodesCount = (soilPile.PileCircumVerticals.Count + 1) * 2;

            VectorX = Vector<double>.Build.Dense(nodesCount, 0);
            VectorRz = Vector<double>.Build.Dense(nodesCount, 0);
            VectorF = Vector<double>.Build.Dense(nodesCount, 0);
            VectorDF = Vector<double>.Build.Dense(nodesCount, 0);
            VectorX0 = Vector<double>.Build.Dense(nodesCount, 0);
            VectorF0 = Vector<double>.Build.Dense(nodesCount, 0);
            VectorRz0 = Vector<double>.Build.Dense(nodesCount, 0);

            VectorR = Vector<double>.Build.Dense(nodesCount, 0);

            SetBeamStiffnesses();
            MatrixK = GenerateElementStiffnessMatrix(BeamStiffnesses);
            SetWeights();

            Initialize();

            RunAnalysis();

            if (_relaxedAcceptCount > 0)
            {
                Warnings.Add(
                    $"荷重-沈下曲線の計算で、収束基準を緩めて受理した荷重段階が {_relaxedAcceptCount} 段階あります" +
                    $" (残差は最大で基準の {_relaxedAcceptWorstRatio:F0} 倍)。曲線の精度が落ちている可能性があります。");
            }
        }

        /// <summary>
        /// 反復が 100 回を超えたら許容値を段階的に緩める (100 回までは元の値、以降 0.5 倍ずつ増え、
        /// 最大で 100 倍)。純粋関数。切り出す前と同じ式。
        /// </summary>
        internal static double RelaxedTolerance(double tolerance, int iterationCount)
            => iterationCount > 100
                ? tolerance * Math.Min(100.0, 1.0 + (iterationCount - 100) * 0.5)
                : tolerance;

        /// <summary>
        /// 反復上限に達したときの受理規則。残差が元の許容値の 1000 倍以内なら受理する。
        /// NaN は受理しない (比較が偽になる)。純粋関数。切り出す前と同じ判定。
        /// </summary>
        /// <remarks>
        /// この受理は 2026-09-19 まで無音だった。受理そのものは変えず、受理した段階の数と
        /// 残差/許容値の比を <see cref="Warnings"/> に集約して利用者へ見せる。
        /// </remarks>
        internal static bool AcceptAtIterationLimit(double norm, double tolerance)
            => norm <= tolerance * 1000;

        /// <summary>緩めた基準で受理したことを数える (Warnings には最後に 1 行で出す)。</summary>
        private void NoteRelaxedAcceptance(double norm)
        {
            _relaxedAcceptCount++;
            double ratio = norm / Tolerance;
            if (ratio > _relaxedAcceptWorstRatio) _relaxedAcceptWorstRatio = ratio;
        }

        private void Initialize()
        {
            FricpMax = 0;
            FricmMax = 0;
            PileWeight = 0;
            foreach (var pileCircumVertical in soilPile.PileCircumVerticals)
            {
                // 引抜き抵抗の W と同じく、地下水位より下は浮力を差し引く。
                PileWeight += soilPile.EffectiveSegmentWeight(pileCircumVertical);

                // 杭周長は PileCircumVertical.Psi (= π×杭径) が唯一の定義。
                // ここで π×D をインライン再計算していると、周長の定義を変えたとき
                // (節杭の節部径や工法別の有効周長など) この荷重ステップ幅だけ旧式で残る。
                // 値は従来と同一。
                // 周面抵抗の考慮有無は PileCircumVertical 側 (杭区間ごとの値) を見る。
                // 生成時は土層の値のコピーだが、沈下ウィンドウのチェックボックスが編集するのは
                // こちらであり、支持力表 (SoilPile.CalculateResistances) もこちらを見ている。
                // 土層側 (GroundLayer) を見ると、同じチェックボックス操作で支持力表だけが反応して
                // 沈下解析が無反応、という食い違いになる。
                if (pileCircumVertical.IsPositiveCircumResistance)
                {
                    FricpMax += pileCircumVertical.Tau2 * pileCircumVertical.Psi * pileCircumVertical.L;
                }
                if (pileCircumVertical.IsNegativeCircumResistance)
                {
                    FricmMax += pileCircumVertical.TauT * pileCircumVertical.Psi * pileCircumVertical.L;
                }
            }
        }

        #endregion

        // 地盤の接線剛性取得メソッド
        public List<double> GetTangentSoilStiffness(string state, Vector<double> xs)
        {
            List<double> tangentStiffnesses = [];
            for (int i = 0; i < pileNodesCount; i++)
            {
                double stiffness = 0;
                for (int j = i - 1; j <= i; j++)
                {
                    if (j == -1 || j == pileNodesCount - 1)
                    { continue; }
                    double s = xs[2 * i] - xs[2 * i + 1]; // 相対変位
                    bool aPC = soilPile.PileCircumVerticals[j].IsPositiveCircumResistance;
                    bool aPT = soilPile.PileCircumVerticals[j].IsNegativeCircumResistance;
                    double tau1 = soilPile.PileCircumVerticals[j].Tau1; // kN/m2
                    double tau2 = soilPile.PileCircumVerticals[j].Tau2; // kN/m2
                    double S1 = soilPile.PileCircumVerticals[j].S1 / 1000.0; // m
                    double S2 = soilPile.PileCircumVerticals[j].S2 / 1000.0; // m
                    double psiL = soilPile.PileCircumVerticals[j].PsiL * 0.5; // m

                    // 単杭の荷重伝達法: 引抜き側も押込みと同じ τ-s (τT で頭打ちにしない)。杭全体の引抜き荷重は
                    // τT から求めた Rt で止める (IsWithinLoadRange)。水平解析の P-S ばねは荷重を止めないので τT で頭打ちにする
                    stiffness += GetTangentStiffnessPilePerimeter(state, s, aPC, aPT, tau1, tau2, S1, S2, psiL);
                }

                if (i == pileNodesCount - 1) // 杭先端抵抗
                {
                    double s = xs[2 * i] - xs[2 * i + 1]; // 相対変位
                    double dp = soilPile.Dp / 1000.0; //m
                    double rpu = soilPile.SettleRpu;
                    double alpha = SettleAlpha;
                    double n = SettleN;

                    stiffness += GetTangentStiffnessPileToeFromSettlement(s, dp, rpu, alpha, n);
                }
                tangentStiffnesses.Add(stiffness);
            }
            return tangentStiffnesses;
        }

        /// <summary>
        /// 現在の <see cref="VectorX"/> から杭節点の地盤反力を計算し
        /// <see cref="VectorRz"/> に格納する（収束後の状態で呼び出す前提）。
        /// <see cref="GetSoilReactionVector"/> の偶数インデックスが杭節点の地盤反力 [kN]。
        /// </summary>
        private void UpdateNodalReactions(string state)
        {
            var reactions = GetSoilReactionVector(state, VectorX);
            VectorRz.Clear();
            reactions.CopyTo(VectorRz);
        }

        // 地盤反力取得メソッド
        public Vector<double> GetSoilReactionVector(string state, Vector<double> xs)
        {
            Vector<double> soilReactions = Vector<double>.Build.Dense(nodesCount, 0);
            for (int i = 0; i < pileNodesCount; i++)
            {
                double soilReaction = 0;
                for (int j = i - 1; j <= i; j++)
                {
                    if (j == -1 || j == pileNodesCount - 1)
                    { continue; }
                    double s = xs[2 * i] - xs[2 * i + 1]; // 相対変位
                    bool aPC = soilPile.PileCircumVerticals[j].IsPositiveCircumResistance;
                    bool aPT = soilPile.PileCircumVerticals[j].IsNegativeCircumResistance;
                    double tau1 = soilPile.PileCircumVerticals[j].Tau1; // kN/m2
                    double tau2 = soilPile.PileCircumVerticals[j].Tau2; // kN/m2
                    double S1 = soilPile.PileCircumVerticals[j].S1 / 1000.0; // m
                    double S2 = soilPile.PileCircumVerticals[j].S2 / 1000.0; // m
                    double psiL = soilPile.PileCircumVerticals[j].PsiL * 0.5; // m

                    // 引抜き側も押込みと同じ τ-s (上の GetTangentSoilStiffness の説明を参照)
                    soilReaction += GetSecantStiffnessPilePerimeter(state, s, aPC, aPT, tau1, tau2, S1, S2, psiL) * s;
                }

                if (i == pileNodesCount - 1) // 杭先端抵抗
                {
                    double settlement = xs[2 * i] - xs[2 * i + 1]; // 相対変位
                    double dp = soilPile.Dp / 1000.0; //m
                    double rpu = soilPile.SettleRpu; // kN
                    double alpha = SettleAlpha;
                    double n = SettleN;

                    soilReaction += GetSecantStiffnessPileToeFromSettlement(settlement, dp, rpu, alpha, n) * settlement;
                }
                soilReactions[2 * i] = soilReaction;
            }
            return soilReactions;
        }

        // Rpから杭先端の沈下量dpを返すメソッド
        private static double GetSettlementPileToe(
            double dp, double rp, double rpu, double alpha, double n)
        {
            return 0.1 * dp * (alpha * (rp / rpu) + (1 - alpha) * Math.Pow(rp / rpu, n));
        }

        // Rp -> Tangent K メソッド
        private static double GetTangentStiffnessPileToeFromRp(
            double rp, double dp, double rpu, double alpha, double n)
        {
            double ktan;
            if (rp < 0)
            {
                ktan = 0;
            }
            else if (rpu <= 1e-12) // rpu≈0のガード（0除算防止）
            {
                ktan = 0;
            }
            else
            {
                double stan = 0.1 * dp * (alpha * (1 / rpu) + n * (1 - alpha) * (1 / rpu) * Math.Pow(rp / rpu, n - 1));
                ktan = (stan > 1e-15) ? 1 / stan : 0; // stan≈0のガード（オーバーフロー防止）
            }
            return ktan;
        }

        // sTarget -> Tangent K メソッド
        // internal 化: 水平解析 (PileVerticalSoilSpringModel) からも呼ぶため
        internal static double GetTangentStiffnessPileToeFromSettlement(
            double settlement, double dp, double rpu, double alpha, double n)
        {
            double ktan;
            if (settlement < 0)
            {
                ktan = 0;
            }
            else if (rpu <= 1e-12) // rpu≈0のガード
            {
                ktan = 0;
            }
            else
            {
                double rp = GetRp(settlement, dp, rpu, alpha, n);
                double stan = 0.1 * dp * (alpha * (1 / rpu) + n * (1 - alpha) * (1 / rpu) * Math.Pow(rp / rpu, n - 1));
                ktan = (stan > 1e-15) ? 1 / stan : 0; // stan≈0のガード
            }
            return ktan;
        }

        // sTarget -> Secant K メソッド
        // internal 化: 水平解析 (PileVerticalSoilSpringModel) からも呼ぶため
        internal static double GetSecantStiffnessPileToeFromSettlement(
            double settlment, double dp, double rpu, double alpha, double n)
        {
            double ksec;
            if (settlment <= 0) // 変位が0以下(0または引抜方向)であれば
            {
                ksec = 0;
            }
            else
            {
                double safeSettlement = Math.Max(settlment, 1e-12); // 0除算防止
                ksec = GetRp(settlment, dp, rpu, alpha, n) / safeSettlement;
            }
            return ksec;
        }

        // sTarget -> Rp メソッド（ニュートンラフソン法）
        // 杭先端支持力は数式に従って上昇し続ける（極限支持力rpuを超えても上昇）
        private static double GetRp(double sTarget, double dp, double rpu, double alpha, double n)
        {
            // 早期リターン
            if (sTarget <= 0 || rpu <= 1e-12) return 0;

            // 極限沈下量（杭径の10%）
            double ultimateSettlement = 0.1 * dp;

            // 良好な初期値を設定（沈下量に応じて調整、rpuを超える場合も考慮）
            double ratio = sTarget / ultimateSettlement;
            double rp = rpu * ratio; // 沈下量比率に応じた初期値

            const int maxIter = 100;
            const double tolerance = 1e-8;

            for (int i = 0; i < maxIter; i++)
            {
                double sn = GetSettlementPileToe(dp, rp, rpu, alpha, n);
                double ktan = GetTangentStiffnessPileToeFromRp(rp, dp, rpu, alpha, n);

                // 収束判定
                if (Math.Abs(sn - sTarget) <= tolerance) break;

                // ktan≈0の場合は更新できないので打ち切り
                if (Math.Abs(ktan) < 1e-15) break;

                rp -= (sn - sTarget) * ktan;

                // rpは0以上（負の支持力は物理的に意味がない）
                rp = Math.Max(0, rp);
            }

            return rp;
        }

        // 杭周面の接線剛性を返すメソッド
        // internal 化: 水平解析 (PileVerticalSoilSpringModel) からも呼ぶため
        /// <param name="tauT">極限引抜き周面抵抗 τT [kN/m²] (負で持つ。大きさを使う)。渡すと、引抜き側 ("negative") は勾配 τ1/S1 で
        /// sT = |τT|·S1/τ1 まで上がり、その先は |τT| で一定。<b>水平解析の P-S ばね (PileVerticalSoilSpringModel) だけが渡す。</b>
        /// 単杭の荷重伝達法は渡さない (NaN): 引抜き側も押込みと同じ τ1→τ2 の曲線で、杭全体の引抜き荷重を τT から求めた Rt で止める。
        /// 水平解析には荷重を止める仕組みが無いので、τT で頭打ちにしないと引抜き抵抗が Σ τ2·ψ·L まで上がり Rtu を超える。</param>
        internal static double GetTangentStiffnessPilePerimeter(
            string state, double s, bool aPC, bool aPT, double tau1, double tau2, double S1, double S2, double psiL,
            double tauT = double.NaN)
        {
            //double PI = Math.PI;
            double ktan;

            // S1が0または非常に小さい場合の安全対策（最小値 1mm = 0.001m として計算）
            const double minS = 0.001; // 1mm
            double safeS1 = Math.Max(S1, minS);
            double safeS2 = Math.Max(S2, safeS1 + minS); // S2はS1より大きくする

            if (state == "initial")
            {
                ktan = 0;
            }
            else if (state == "positive" && aPC == false)
            {
                ktan = 0;
            }
            else if (state == "negative" && aPT == false)
            {
                ktan = 0;
            }
            else if (state == "negative" && double.IsFinite(tauT))
            {
                // 引抜き: 勾配 τ1/S1 で sT = |τT|·S1/τ1 まで、その先は |τT| で一定 (剛性は極小値を残す)
                double capT = Math.Abs(tauT);
                double sT = tau1 > 0 ? capT * safeS1 / tau1 : 0.0;
                ktan = Math.Abs(s) <= sT ? tau1 / safeS1 * psiL : tau1 / safeS1 * psiL * 0.001;
            }
            else if (Math.Abs(s) <= safeS1)
            {
                ktan = tau1 / safeS1 * psiL;
            }
            else if (Math.Abs(s) <= safeS2)
            {
                double denom = safeS2 - safeS1;
                if (Math.Abs(denom) < minS) denom = minS;
                ktan = (tau2 - tau1) / denom * psiL;
            }
            else
            {
                // 塑性状態では剛性をほぼゼロに（tau2で抵抗力一定）
                // 数値安定性のため極小値を残す
                ktan = tau1 / safeS1 * psiL * 0.001;
            }
            return ktan;
        }

        // 杭周面の割線剛性を返すメソッド
        // internal 化: 水平解析 (PileVerticalSoilSpringModel) からも呼ぶため
        internal static double GetSecantStiffnessPilePerimeter(
            string state, double s, bool aPC, bool aPT, double tau1, double tau2, double S1, double S2, double psiL,
            double tauT = double.NaN)
        {
            double ksec;

            // S1が0または非常に小さい場合の安全対策（最小値 1mm = 0.001m として計算）
            const double minS = 0.001; // 1mm
            double safeS1 = Math.Max(S1, minS);
            double safeS2 = Math.Max(S2, safeS1 + minS); // S2はS1より大きくする

            if (state == "initial")
            {
                ksec = 0;
            }
            else if (state == "positive" && aPC == false)
            {
                ksec = 0;
            }
            else if (state == "negative" && aPT == false)
            {
                ksec = 0;
            }
            else if (state == "negative" && double.IsFinite(tauT))
            {
                // 引抜き: 勾配 τ1/S1 で sT = |τT|·S1/τ1 まで、その先は |τT| で一定
                double capT = Math.Abs(tauT);
                double sT = tau1 > 0 ? capT * safeS1 / tau1 : 0.0;
                double absS = Math.Max(Math.Abs(s), minS * 1e-6);   // 0除算防止
                ksec = Math.Abs(s) <= sT ? tau1 / safeS1 * psiL : capT / absS * psiL;
            }
            else if (Math.Abs(s) <= safeS1)
            {
                ksec = tau1 / safeS1 * psiL;
            }
            else if (Math.Abs(s) <= safeS2)
            {
                double absS = Math.Max(Math.Abs(s), minS); // 0除算防止
                double denom = safeS2 - safeS1;
                if (Math.Abs(denom) < minS) denom = minS;
                ksec = ((tau2 - tau1) / denom * (Math.Abs(s) - safeS1) + tau1) / absS * psiL;
            }
            else
            {
                double absS = Math.Max(Math.Abs(s), minS); // 0除算防止
                ksec = tau2 / absS * psiL;
            }
            return ksec;
        }


        // 杭体要素剛性の取得メソッド
        [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(BeamStiffnesses))]
        public void SetBeamStiffnesses()
        {
            BeamStiffnesses = [];
            foreach (var pileCircumVertical in soilPile.PileCircumVerticals)
            {
                BeamStiffnesses.Add(pileCircumVertical.PileBodySegment.PileSection.EA / pileCircumVertical.L);　// kN/m
            }
        }

        // 重量[kN]の取得メソッド
        public void SetWeights()
        {
            // 地下水位より下は浮力を差し引いた自重 (SoilPile.NodeSelfWeights が唯一の定義)。
            Weights.AddRange(soilPile.NodeSelfWeights()); // kN
        }

        // 剛性マトリクスの杭体部分を組み立てる共通メソッド
        private static void AddPileStiffness(Matrix<double> matrix, List<double> pileStiffness)
        {
            for (int i = 0; i < pileStiffness.Count; i++)
            {
                matrix[2 * i, 2 * i] += pileStiffness[i];
                matrix[2 * i, 2 * i + 2] -= pileStiffness[i];
                matrix[2 * i + 2, 2 * i] -= pileStiffness[i];
                matrix[2 * i + 2, 2 * i + 2] += pileStiffness[i];
            }
        }

        // 要素による剛性マトリクス生成メソッド（杭体のみ）
        public Matrix<double> GenerateElementStiffnessMatrix(List<double> pileStiffness)
        {
            var matrix = Matrix<double>.Build.Dense(nodesCount, nodesCount, 0.0);
            AddPileStiffness(matrix, pileStiffness);
            return matrix;
        }

        // 剛性マトリクスの生成メソッド（杭体＋地盤）
        public Matrix<double> GenerateStiffnessMatrix(List<double> pileStiffness, List<double> soilStiffness)
        {
            var matrix = Matrix<double>.Build.Dense(nodesCount, nodesCount, 0.0);
            AddPileStiffness(matrix, pileStiffness);

            for (int i = 0; i < soilStiffness.Count; ++i)
            {
                matrix[2 * i, 2 * i] += soilStiffness[i];
                matrix[2 * i, 2 * i + 1] -= soilStiffness[i];
                matrix[2 * i + 1, 2 * i] -= soilStiffness[i];
                matrix[2 * i + 1, 2 * i + 1] += soilStiffness[i];
            }
            return matrix;
        }

        // 解法メソッド
        public Vector<double> SolveDisp(
            List<double> beamStiffnesses, List<double> soilStiffnesses, Vector<double> forceVector, Vector<double> vectorX)
        {
            Matrix<double> stiffnessMatrix = GenerateStiffnessMatrix(beamStiffnesses, soilStiffnesses);
            List<double> forcedDispList = [];
            for (int i = 0; i < ForcedSoilDispList.Count; i++)
            {
                forcedDispList.Add(ForcedSoilDispList[i] - vectorX[2 * i + 1]);
            }

            ForcedDispTransfer(stiffnessMatrix, forceVector, forcedDispList);

            return stiffnessMatrix.Solve(forceVector);
        }

        // 地盤の強制変位の考慮
        private void ForcedDispTransfer(Matrix<double> stiffnessMatrix, Vector<double> forceVector, List<double> forcedDispList)
        {
            // 荷重ベクトルへの操作
            for (int i = 0; i < forcedDispList.Count; i++)
            {
                for (int j = 0; j < forceVector.Count; j++) // すべての項目
                {
                    forceVector[j] -= stiffnessMatrix[j, i * 2 + 1] * forcedDispList[i];
                }
            }

            for (int i = 0; i < forcedDispList.Count; i++)
            {
                forceVector[i * 2 + 1] = forcedDispList[i];
            }

            // 剛性マトリクスの変換
            for (int i = 0; i < forcedDispList.Count; i++)
            {
                stiffnessMatrix[i * 2 + 1, i * 2 + 1] = 1.0; // 剛性マトリクスの該当要素を1に設定
                for (int j = 0; j < nodesCount; j++) // すべての項目
                {
                    if (i * 2 + 1 == j) continue; // 自分自身の方程式番号はスキップ
                    stiffnessMatrix[i * 2 + 1, j] = 0.0; // 剛性マトリクスの該当要素をゼロに設定
                    stiffnessMatrix[j, i * 2 + 1] = 0.0; // 剛性マトリクスの該当要素をゼロに設定
                }
            }
        }

        // 解析実行メソッド
        private void RunAnalysis()
        {
            RunInitialStateAnalysis();

            // 押込側（圧縮）と引抜側（引張）を、どちらも荷重増分（荷重制御）で解く。
            // 変位制御法も実装されていたが、画面から一度も選べないまま、引張側の符号と
            // 極限の判定に誤りを抱えていたので削除した (2026-09-11。履歴は fd527cd 以降)。
            for (int pn = -1; pn <= 1; pn += 2)
            {
                string state = (pn == -1) ? "positive" : "negative";

                RunLoadIncrementAnalysis(state, pn);
            }

            RecordResults();
        }

        // 解析初期化メソッド
        private void RunInitialStateAnalysis()
        {
            //string state = "initial";
            string state = "positive";
            VectorX.Clear();
            VectorRz.Clear();
            // NOTE: 旧実装では VectorRz[^1] = PileWeight; としていたが、
            // 正しい節点反力は収束後に UpdateNodalReactions() で組み立てるため不要

            for (int i = 0; i < pileNodesCount; i++) // 初期化
            {
                ForcedSoilDispList.Add(0);
                VectorDF[2 * i] += Weights[i];
            }

            VectorF += VectorDF;
            VectorR -= VectorDF;

            if (VectorR.L2Norm() / VectorF.L2Norm() != 0)
            {
                // TryConvergenceCalculationを使用して、収束失敗時もエラーではなく警告として処理
                bool converged = TryConvergenceCalculation(state);
                if (!converged)
                {
                    // 収束しなかった場合は警告をトレースに出力し、計算は継続
                    // 残差は二乗しない比。水平解析 (AnaModel.NormsROnNormsFint) は
                    // 二乗の比なので、同じ数字でも意味が違う (README の「暗黙の前提」参照)。
                    double norm = VectorR.L2Norm() / VectorF.L2Norm();
                    System.Diagnostics.Trace.TraceWarning(
                        $"初期状態の収束計算が完了しませんでした。残差ノルム: {norm:E3}。計算結果の精度が低下する可能性があります。");
                    Warnings.Add($"自重による初期状態の計算が収束しませんでした (残差 {norm:E2})。荷重-沈下曲線の精度が落ちている可能性があります。");
                }

                double settlement = VectorX[^2];
                double dp = soilPile.Dp / 1000.0;
                double rpu = soilPile.SettleRpu;
                double alpha = SettleAlpha;
                double n = SettleN;
                double rzToe = GetRp(settlement, dp, rpu, alpha, n);

                // 収束後の VectorX から節点反力を組み立てて VectorRz に格納
                UpdateNodalReactions(state);

                VectorX0 = VectorX.Clone();
                VectorF0 = VectorF.Clone();
                VectorRz0 = VectorRz.Clone();
                VectorX.Clear();

                Fs.Add(VectorF.Clone()); // 荷重
                Rs.Add(VectorRz.Clone()); // 反力
                Ds.Add(VectorX0.Clone()); // 変位
                RzToes.Add(rzToe); // 杭先端反力
            }
            else
            {
                VectorX0.Clear();
                VectorF0.Clear();
                VectorX.Clear();
            }

            ForcedSoilDispList = []; // 初期化
            for (int i = 0; i < VectorX0.Count / 2 - 1; i++)
            {
                //ForcedSoilDispList.Add(VectorX0[i * 2]);
                ForcedSoilDispList.Add(0);
            }
            ForcedSoilDispList.Add(0);

            // VectorX0の調整
            for (int i = 0; i < VectorX0.Count / 2 - 1; i++)
            {
                //VectorX0[2 * i + 1] = VectorX0[2 * i];
            }

            //Fs.Add(VectorF); // 荷重
            //Rs.Add(VectorRz); // 反力
            //Ds.Add(VectorX); // 変位
            //RzToes.Add(rzToe); // 杭先端反力
        }

        // 圧縮側・引張側荷重増分解析本体
        private void RunLoadIncrementAnalysis(string state, int pn)
        {
            VectorX = VectorX0.Clone();
            VectorF = VectorF0.Clone();
            VectorRz.Clear();
            VectorR.Clear();

            double step = (pn == -1) ? GetStepCompression(soilPile.SettleRpu, FricpMax) : GetStepTension(FricmMax, PileWeight);
            double minStep = Math.Abs(step) * 0.01; // 最小ステップ（初期の1%）
            VectorDF.Clear();
            VectorDF[0] = step;

            var limitFlags = new LimitFlags();

            do
            {
                // 収束失敗時のバックアップ用に状態を保存。荷重段階の適用 (ApplyLoadIncrements) と収束計算が
                // 書き換えるものはすべて控える: 変位 X・荷重 F・残差 R・限界値の到達の印・限界値の直前の荷重 prevF0。
                // 2026-10-11 まで X と F しか戻しておらず、
                //  ・印が残る: 限界値 (例 R_ULS) へ合わせた段階が失敗すると「到達済み・丁度」の印が立ったまま
                //    半分の刻みで再試行し、R_ULS ではない荷重の行を極限 (***) として記録して打ち切っていた。
                //    使用限界 (R_SLS) で失敗すると「到達済み」の印のせいで R_SLS の行そのものを飛ばしていた
                //  ・R が残る: 再試行の 1 回目の反復が、失敗した反復の残差 (戻した X と食い違う) から始まっていた
                var backupVectorX = VectorX.Clone();
                var backupVectorF = VectorF.Clone();
                var backupVectorR = VectorR.Clone();
                var backupFlags = limitFlags.Clone();
                double backupPrevF0 = prevF0;

                ApplyLoadIncrements(pn, limitFlags);

                bool converged = TryConvergenceCalculation(state);
                if (converged && FailLoadStepForTesting?.Invoke(limitFlags.JustReachedLimitName) == true)
                    converged = false;

                if (!converged)
                {
                    // 収束失敗：状態を復元してステップを半分に
                    VectorX = backupVectorX;
                    VectorF = backupVectorF;
                    VectorR = backupVectorR;
                    limitFlags = backupFlags;
                    prevF0 = backupPrevF0;

                    double currentStep = Math.Abs(VectorDF[0]);
                    if (currentStep <= minStep)
                    {
                        // 刻みを最初の 1% まで縮めても収束しない → ここで打ち切る。
                        // 極限荷重に達したとは限らない (数値上の打切り)。曲線は最後に収束した点までで、極限 (***) の行は記録しない。
                        // 以前はヘルプに「その点を極限とみなす」とだけ書き、利用者には何も知らせていなかった (外部レビュー 2026-11-20)
                        double reached = Math.Abs(VectorF[0] - Weights[0]);
                        double target = Math.Abs(pn == -1 ? soilPile.R_ULS : soilPile.Rt_ULS);
                        Warnings.Add($"{(pn == -1 ? "押込み" : "引抜き")}側: 杭頭荷重 {reached:N0} kN から先が収束しなくなり、"
                            + $"極限荷重 {target:N0} kN に届く前に打ち切りました (荷重の刻みを {currentStep:N1} kN まで縮めても収束しませんでした)。"
                            + "荷重-沈下曲線は最後に収束した点までです。極限荷重に達したことを示すものではありません。");
                        break;
                    }

                    // ステップを半分に縮小
                    VectorDF[0] = VectorDF[0] / 2;
                    continue; // 縮小したステップで再試行
                }

                double settlement = VectorX[^2];
                double dp = soilPile.Dp / 1000.0;
                double rpu = soilPile.SettleRpu;
                double alpha = SettleAlpha;
                double n = SettleN;
                double rzToe = GetRp(settlement, dp, rpu, alpha, n);

                // 収束後の VectorX から節点反力を組み立てて VectorRz に格納
                UpdateNodalReactions(state);

                if (state == "positive")
                {
                    Fs.Add(VectorF.Clone()); // 荷重
                    Rs.Add(VectorRz.Clone()); // 反力
                    Ds.Add(VectorX.Clone()); // 変位
                    RzToes.Add(rzToe); // 杭先端反力

                    if (limitFlags.IsAnyJustLimit)
                        RecordLimitState(VectorF, VectorRz, VectorX, rzToe, true);
                }
                else // negative
                {
                    Fs.Insert(0, VectorF.Clone()); // 荷重
                    Rs.Insert(0, VectorRz.Clone()); // 反力
                    Ds.Insert(0, VectorX.Clone()); // 変位
                    RzToes.Insert(0, rzToe); // 杭先端反力

                    if (limitFlags.IsAnyJustLimit)
                        RecordLimitState(VectorF, VectorRz, VectorX, rzToe, false);
                }

                if (limitFlags.IsAnyJustULS)
                    break;

            }
            while (IsWithinLoadRange(VectorF[0] - Weights[0], pn));
        }

        // 荷重増分の判定・適用
        private void ApplyLoadIncrements(int pn, LimitFlags flags)
        {
            // 限界値
            double r_SLS = soilPile.R_SLS;
            double r_DLS = soilPile.R_DLS;
            double r_ULS = soilPile.R_ULS;
            double rt_SLS = soilPile.Rt_SLS;
            double rt_DLS = soilPile.Rt_DLS;
            double rt_ULS = soilPile.Rt_ULS;

            // 荷重増分ベクトル
            Vector<double> tempDeltaF = Vector<double>.Build.Dense(nodesCount, 0);

            if (pn == -1) // 圧縮側
            {
                if (VectorF[0] + VectorDF[0] - Weights[0] > r_SLS && !flags.IsR_SLS)
                {
                    prevF0 = VectorF[0];
                    tempDeltaF[0] = r_SLS - (VectorF[0] - Weights[0]);
                    VectorF += tempDeltaF;
                    VectorR -= tempDeltaF;
                    flags.IsR_SLS = true;
                    flags.IsJustR_SLS = true;
                }
                else if (VectorF[0] + VectorDF[0] - Weights[0] > r_DLS && !flags.IsR_DLS)
                {
                    prevF0 = VectorF[0];
                    tempDeltaF[0] = r_DLS - (VectorF[0] - Weights[0]);
                    VectorF += tempDeltaF;
                    VectorR -= tempDeltaF;
                    flags.IsR_DLS = true;
                    flags.IsJustR_DLS = true;
                }
                else if (VectorF[0] + VectorDF[0] - Weights[0] > r_ULS && !flags.IsR_ULS)
                {
                    prevF0 = VectorF[0];
                    tempDeltaF[0] = r_ULS - (VectorF[0] - Weights[0]);
                    VectorF += tempDeltaF;
                    VectorR -= tempDeltaF;
                    flags.IsR_ULS = true;
                    flags.IsJustR_ULS = true;
                }
                else if (flags.IsJustR_SLS)
                {
                    tempDeltaF[0] = (prevF0 + VectorDF[0] - Weights[0]) - r_SLS;
                    VectorF += tempDeltaF;
                    VectorR -= tempDeltaF;
                    flags.IsJustR_SLS = false;
                }
                else if (flags.IsJustR_DLS)
                {
                    tempDeltaF[0] = (prevF0 + VectorDF[0] - Weights[0]) - r_DLS;
                    VectorF += tempDeltaF;
                    VectorR -= tempDeltaF;
                    flags.IsJustR_DLS = false;
                }
                else
                {
                    VectorF += VectorDF;
                    VectorR -= VectorDF;
                }
            }
            else // 引抜側 (pn == 1)
            {
                // rt_SLS, rt_DLS, rt_ULSは負の値で格納されている
                if (VectorF[0] + VectorDF[0] - Weights[0] < rt_SLS && !flags.IsRt_SLS)
                {
                    prevF0 = VectorF[0];
                    tempDeltaF[0] = rt_SLS - (VectorF[0] - Weights[0]);
                    VectorF += tempDeltaF;
                    VectorR -= tempDeltaF;
                    flags.IsRt_SLS = true;
                    flags.IsJustRt_SLS = true;
                }
                else if (VectorF[0] + VectorDF[0] - Weights[0] < rt_DLS && !flags.IsRt_DLS)
                {
                    prevF0 = VectorF[0];
                    tempDeltaF[0] = rt_DLS - (VectorF[0] - Weights[0]);
                    VectorF += tempDeltaF;
                    VectorR -= tempDeltaF;
                    flags.IsRt_DLS = true;
                    flags.IsJustRt_DLS = true;
                }
                else if (VectorF[0] + VectorDF[0] - Weights[0] < rt_ULS && !flags.IsRt_ULS)
                {
                    prevF0 = VectorF[0];
                    tempDeltaF[0] = rt_ULS - (VectorF[0] - Weights[0]);
                    VectorF += tempDeltaF;
                    VectorR -= tempDeltaF;
                    flags.IsRt_ULS = true;
                    flags.IsJustRt_ULS = true;
                }
                else if (flags.IsJustRt_SLS)
                {
                    tempDeltaF[0] = (prevF0 + VectorDF[0] - Weights[0]) - rt_SLS;
                    VectorF += tempDeltaF;
                    VectorR -= tempDeltaF;
                    flags.IsJustRt_SLS = false;
                }
                else if (flags.IsJustRt_DLS)
                {
                    tempDeltaF[0] = (prevF0 + VectorDF[0] - Weights[0]) - rt_DLS;
                    VectorF += tempDeltaF;
                    VectorR -= tempDeltaF;
                    flags.IsJustRt_DLS = false;
                }
                else
                {
                    VectorF += VectorDF;
                    VectorR -= VectorDF;
                }
            }
        }

        // 結果記録
        private void RecordLimitState(Vector<double> VectorF, Vector<double> VectorRz, Vector<double> VectorX, double rzToe, bool isPositive)
        {
            if (isPositive)
            {
                FsLimit.Add(VectorF);
                RsLimit.Add(VectorRz);
                DsLimit.Add(VectorX);
                RzToesLimit.Add(rzToe);
            }
            else　// (isNegative)
            {
                FsLimit.Insert(0, VectorF);
                RsLimit.Insert(0, VectorRz);
                DsLimit.Insert(0, VectorX);
                RzToesLimit.Insert(0, rzToe);
            }
        }

        // 荷重範囲判定
        // Rt_ULS等は負の値で格納されている（引張は負）
        private bool IsWithinLoadRange(double pileTopLoad, int pn)
        {
            double r_ULS = soilPile.R_ULS;
            double rt_ULS = soilPile.Rt_ULS;
            // 圧縮側: 荷重がR_ULS以下なら継続
            // 引張側: 荷重がRt_ULS以上なら継続（rt_ULSは負値なので、荷重がより負になるまで継続）
            return (pn == -1) ? (pileTopLoad <= r_ULS) : (pileTopLoad >= rt_ULS);
        }


        private class LimitFlags
        {
            public bool IsR_SLS, IsJustR_SLS, IsR_DLS, IsJustR_DLS, IsR_ULS, IsJustR_ULS;
            public bool IsRt_SLS, IsJustRt_SLS, IsRt_DLS, IsJustRt_DLS, IsRt_ULS, IsJustRt_ULS;
            public bool IsAnyJustLimit => IsJustR_SLS || IsJustR_DLS || IsJustR_ULS || IsJustRt_SLS || IsJustRt_DLS || IsJustRt_ULS;
            public bool IsAnyJustULS => IsJustR_ULS || IsJustRt_ULS;

            /// <summary>この段階で丁度合わせた限界値の名前 (無ければ null)。</summary>
            public string? JustReachedLimitName =>
                IsJustR_SLS ? "R_SLS" : IsJustR_DLS ? "R_DLS" : IsJustR_ULS ? "R_ULS"
                : IsJustRt_SLS ? "Rt_SLS" : IsJustRt_DLS ? "Rt_DLS" : IsJustRt_ULS ? "Rt_ULS" : null;

            /// <summary>荷重段階が失敗したときに戻すための写し (bool だけなので浅い写しで足りる)。</summary>
            public LimitFlags Clone() => (LimitFlags)MemberwiseClone();
        }

        /// <summary>
        /// テスト用: 収束した荷重段階を、失敗したものとして扱わせる。引数はその段階で丁度合わせた限界値の名前
        /// ("R_SLS" など。無ければ null)。true を返すと、その段階は収束しなかった扱いになり、状態を戻して刻みを半分にする。
        /// 収束計算を実際に失敗させる入力を作るのは難しいので、失敗後の巻き戻しをこの入口で確かめる。
        /// 解析はコンストラクタの中で走るので、スレッドごとの静的な入口にしている。
        /// </summary>
        [ThreadStatic]
        internal static Func<string?, bool>? FailLoadStepForTesting;


        // 収束ループ（例外なしで結果を返す版）
        private bool TryConvergenceCalculation(string state)
        {
            double norm = double.MaxValue;
            double prevNorm = double.MaxValue;
            int iterationCount = 0;
            double damping = 0.8;
            int stagnationCount = 0;
            const int maxIterations = 200;

            // 許容値を動的に調整（反復が進むにつれて少し緩和）
            double currentTolerance = Tolerance;

            while (norm > currentTolerance)
            {
                iterationCount += 1;

                // 反復回数が多くなったら許容値を段階的に緩和（最大100倍まで）
                currentTolerance = RelaxedTolerance(Tolerance, iterationCount);

                if (iterationCount >= maxIterations)
                {
                    // 許容値を大幅に緩和しても収束しない場合のみ失敗。
                    // 1000 倍以内で受理したことは Warnings に集約して利用者へ見せる。
                    if (!AcceptAtIterationLimit(norm, Tolerance))
                    {
                        return false;
                    }
                    NoteRelaxedAcceptance(norm);
                    return true;
                }

                List<double> soilTangentStiffnesses = GetTangentSoilStiffness(state, VectorX);
                Vector<double> U = SolveDisp(BeamStiffnesses, soilTangentStiffnesses, -VectorR, VectorX);

                if (!U.ForAll(double.IsFinite))
                {
                    return false;
                }

                VectorX += damping * U;
                Vector<double> T = FindT(state);
                VectorR = T - VectorF;
                norm = VectorR.L2Norm() / VectorF.L2Norm();

                if (!double.IsFinite(norm))
                {
                    return false;
                }

                // 適応的減衰係数調整（より積極的に）
                if (norm > prevNorm * 0.99)
                {
                    stagnationCount++;
                    if (stagnationCount >= 3) // 3回停滞で調整（以前は5回）
                    {
                        damping = Math.Max(0.05, damping * 0.6); // より大きく減衰
                        stagnationCount = 0;
                    }
                }
                else
                {
                    stagnationCount = 0;
                    if (norm < prevNorm * 0.5 && damping < 0.95)
                    {
                        damping = Math.Min(0.95, damping * 1.2); // より大きく回復
                    }
                }
                prevNorm = norm;
            }
            // 緩めた許容値 (100 反復超) で抜けたなら、それも受理として数える
            if (norm > Tolerance)
                NoteRelaxedAcceptance(norm);
            return true;
        }

        // 内力
        private Vector<double> FindT(string state)
        {
            // Find T
            Vector<double> T = GetSoilReactionVector(state, VectorX) + MatrixK * VectorX;

            return T;
        }

        // 引張ステップ
        private static double GetStepTension(double fricmMax, double pileWeight)
        {
            // 引張容量 = 摩擦力 - 杭自重
            // 摩擦力が杭自重より大きい場合でも、最小ステップで引張解析を実行
            double pmin = fricmMax - pileWeight;

            // 引張容量がない場合（摩擦力が自重を上回る場合）でも、
            // 負の変位（浮き上がり）方向の解析を行うため最小ステップを使用
            if (pmin >= 0)
            {
                // 最小ステップで解析（摩擦力 > 自重の場合）
                return -10;
            }

            return pmin switch
            {
                >= -1000 => -10,
                >= -5000 => -50,
                >= -10000 => -100,
                >= -50000 => -500,
                >= -100000 => -1000,
                _ => -5000
            };
        }

        // 圧縮ステップ
        private static double GetStepCompression(double rpu, double fripMax)
        {
            double pmax = rpu + fripMax;
            return pmax switch
            {
                <= 0 => 0,
                <= 1000 => 10,
                <= 5000 => 50,
                <= 10000 => 100,
                <= 50000 => 500,
                <= 100000 => 1000,
                _ => 5000
            };
        }

        #region Results
        private void RecordResults()
        {
            RecordLoadDisplacementResults();
            RecordLimitStateResults();
        }

        // 結果をLoadDisplacementsに記録
        private void RecordLoadDisplacementResults()
        {
            for (int i = 0; i < Fs.Count; i++)
            {
                LoadDisplacements.Add(new LoadDisplacement
                {
                    F0s = Fs[i][0],
                    D0s = Ds[i][0] * 1000.0,
                    Dns = Ds[i][^2] * 1000.0,
                    DD0s = (Ds[i][0] - VectorX0[0]) * 1000.0,
                    DDns = (Ds[i][^2] - VectorX0[^2]) * 1000.0,
                    //DD0s = Ds[i][0] * 1000.0,
                    //DDns = Ds[i][^2] * 1000.0,
                    PileTopLoad = Fs[i][0] - Weights[0],
                    RzToe = RzToes[i],
                    //Weight = -PileWeight,
                    Weight = PileWeight,
                    RzCircum = Fs[i][0] - Weights[0] + PileWeight - RzToes[i]
                });
            }
        }

        private void RecordLimitStateResults()
        {
            for (int i = 0; i < FsLimit.Count; i++)
            {
                LoadDisplacementsLimit.Add(new LoadDisplacement
                {
                    F0s = FsLimit[i][0],
                    D0s = DsLimit[i][0] * 1000.0,
                    Dns = DsLimit[i][^2] * 1000.0,
                    DD0s = (DsLimit[i][0] - VectorX0[0]) * 1000.0,
                    DDns = (DsLimit[i][^2] - VectorX0[^2]) * 1000.0,
                    //DD0s = DsLimit[i][0] * 1000.0,
                    //DDns = DsLimit[i][^2]  * 1000.0,
                    PileTopLoad = FsLimit[i][0] - Weights[0],
                    RzToe = RzToesLimit[i],
                    //Weight = -PileWeight,
                    Weight = PileWeight,
                    RzCircum = FsLimit[i][0] - Weights[0] + PileWeight - RzToesLimit[i],
                    Note = "***"
                });
            }
        }
        #endregion

        /// <summary>
        /// 指定した杭頭荷重に対する変位ベクトルを返す
        /// LoadDisplacementsの結果から線形補間して求める（荷重制御解析結果を利用）
        /// </summary>
        public Vector<double>? GetDisplacementForGivenLoad(double pileTopForce)
            => GetDisplacementForGivenLoad(pileTopForce, out _);

        /// <summary>
        /// <see cref="GetDisplacementForGivenLoad(double)"/> に、軸力が曲線の範囲の外だったか
        /// (<paramref name="beyondCurve"/>) を添えたもの。範囲外のときは曲線の端の値を返すので、実際の沈下はそれより大きい
        /// (下限)。呼び出し側は結果にこの状態を残し、表示・検定で明示すること。
        /// </summary>
        public Vector<double>? GetDisplacementForGivenLoad(double pileTopForce, out bool beyondCurve)
        {
            beyondCurve = false;
            // LoadDisplacementsから補間して沈下量を求める
            if (LoadDisplacements == null || LoadDisplacements.Count < 2)
            {
                // 曲線が 2 点に満たない (解析が最初の荷重段階で行き詰まった等)。
                // 呼び出し側は null を受けて「何もしない」ので、沈下量は前回の値が残る。
                // 黙って古い値が残るのが一番わかりにくいので、知らせる
                const string note = "荷重-沈下曲線が得られなかったため、沈下量を更新できませんでした。";
                if (!Warnings.Contains(note)) Warnings.Add(note);
                return null;
            }

            // 荷重でソートされたリストを作成
            var sortedList = LoadDisplacements.OrderBy(ld => ld.PileTopLoad).ToList();

            var at = InterpolateAtLoad(sortedList, pileTopForce);
            if (at is not { } p)
            {
                // 範囲内のはずなのに、どの区間にも入らなかった。軸力が数値でない (NaN) と
                // 比較がすべて偽になるのでここへ来る。呼び出し側は null を受けて「何もしない」ので、沈下量は前回の値が
                // そのまま残る。黙って古い値が残るのが一番わかりにくいので、知らせる
                string note = double.IsFinite(pileTopForce)
                    ? $"軸力 {pileTopForce:F0} kN に対する沈下量を荷重-沈下曲線から求められませんでした。沈下量を更新できませんでした。"
                    : "軸力が数値でないため、沈下量を荷重-沈下曲線から求められませんでした。沈下量を更新できませんでした。";
                if (!Warnings.Contains(note)) Warnings.Add(note);
                return null;
            }

            // 最大荷重を超えたときは端の値を返す。曲線が途中で終わっている (極限状態に達した) と
            // 沈下量を小さく見積もるので、端の値を使ったことは Warnings で知らせる
            if (p.AboveCurve)
            {
                string note = $"軸力 {pileTopForce:F0} kN は荷重-沈下曲線の範囲 (最大 {sortedList[^1].PileTopLoad:F0} kN) を超えています。曲線の端の沈下量を使いました。";
                if (!Warnings.Contains(note)) Warnings.Add(note);
            }
            beyondCurve = p.BeyondCurve;
            var result = Vector<double>.Build.Dense(nodesCount);
            result[0] = p.DD0s / 1000.0; // mm -> m
            result[^2] = p.DDns / 1000.0; // mm -> m
            return result;
        }

        /// <summary>
        /// 荷重-沈下曲線 (<paramref name="curve"/>) から、杭頭荷重 <paramref name="pileTopForce"/> [kN] での杭頭沈下量 [m] を求める。
        /// 単杭沈下量 (<see cref="GetDisplacementForGivenLoad(double, out bool)"/> の杭頭の値) と<b>同じ補間</b>
        /// (<see cref="InterpolateAtLoad"/>) で、群杭沈下解析（基礎梁あり）が、再配分した杭頭荷重での単杭沈下を求めるのに使う。
        /// 曲線が 2 点に満たない・荷重が数値でないときは null。
        /// 荷重が曲線の最大荷重を超えるときは端の値を返し <paramref name="aboveCurve"/> を立てる (実際の沈下はそれより大きい)。
        /// </summary>
        public static double? PileTopSettlementAt(IEnumerable<LoadDisplacement>? curve, double pileTopForce, out bool aboveCurve)
        {
            aboveCurve = false;
            var sorted = curve?.OrderBy(ld => ld.PileTopLoad).ToList();
            if (sorted == null || sorted.Count < 2) return null;
            if (InterpolateAtLoad(sorted, pileTopForce) is not { } p) return null;
            aboveCurve = p.AboveCurve;
            return p.DD0s / 1000.0; // mm -> m
        }

        /// <summary>
        /// 荷重で並べた曲線 (2 点以上) を杭頭荷重で線形補間した、杭頭 (DD0s) と先端 (DDns) の沈下量 [mm]。
        /// 最小荷重以下・最大荷重以上は端の値 (BeyondCurve: 端より外。AboveCurve: そのうち最大荷重より大きい側)。
        /// 荷重が数値でなければ null (比較がすべて偽になり、どの区間にも入らない)。
        /// 単杭沈下量と群杭沈下解析（基礎梁あり）の単杭沈下が同じ値になるよう、補間はここ 1 か所に置く。
        /// </summary>
        private static (double DD0s, double DDns, bool BeyondCurve, bool AboveCurve)? InterpolateAtLoad(
            List<LoadDisplacement> sortedList, double pileTopForce)
        {
            // 最小荷重以下の場合は最小値を返す (最小荷重より小さければ範囲外 = 引抜き側の端の値)
            if (pileTopForce <= sortedList[0].PileTopLoad)
                return (sortedList[0].DD0s, sortedList[0].DDns, pileTopForce < sortedList[0].PileTopLoad, false);

            // 最大荷重以上の場合は最大値を返す
            if (pileTopForce >= sortedList[^1].PileTopLoad)
            {
                bool above = pileTopForce > sortedList[^1].PileTopLoad;
                return (sortedList[^1].DD0s, sortedList[^1].DDns, above, above);
            }

            // 線形補間
            for (int i = 0; i < sortedList.Count - 1; i++)
            {
                var lower = sortedList[i];
                var upper = sortedList[i + 1];

                if (pileTopForce >= lower.PileTopLoad && pileTopForce <= upper.PileTopLoad)
                {
                    double ratio = (pileTopForce - lower.PileTopLoad) / (upper.PileTopLoad - lower.PileTopLoad);
                    double d0s = lower.DD0s + ratio * (upper.DD0s - lower.DD0s);
                    double dns = lower.DDns + ratio * (upper.DDns - lower.DDns);
                    return (d0s, dns, false, false);
                }
            }
            return null;
        }

    }
}

