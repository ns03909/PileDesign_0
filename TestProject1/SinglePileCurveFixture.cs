using PileDesign.FEM;
using PileDesign.Models.InputData;
using System.Collections.ObjectModel;
using System.Linq;

namespace TestProject1
{
    /// <summary>
    /// 単杭沈下解析の結果 (荷重-沈下曲線) の代わりを、杭の土層-杭セットに付ける。
    ///
    /// <para>群杭沈下解析（基礎梁あり）は杭頭ばねに単杭沈下と群杭沈下を直列に使うので、曲線が無い杭があると解かない
    /// (2026-12-06 から)。単杭沈下解析そのものを走らせると遅く、検査したいこと (反復・再配分) と関係のない
    /// 条件まで混ざるので、原点を通る直線の曲線を置く。直線なので、荷重を何倍にしても沈下は同じ倍率で増える
    /// (比例の検査が成り立つ)。</para>
    /// </summary>
    internal static class SinglePileCurveFixture
    {
        /// <summary>既定の単杭沈下の剛性 [kN/mm]。1000 kN で 1 mm (群杭沈下と同じ桁にして、直列の効き目が見えるようにする)。</summary>
        internal const double DefaultStiffness_kN_per_mm = 1000.0;

        /// <summary>曲線の端の荷重 [kN]。検査で掛ける荷重 (100 倍まで) が届かない大きさ。</summary>
        internal const double DefaultMaxLoad_kN = 1.0e7;

        /// <summary>杭が使う土層-杭セットのすべてに、原点を通る直線の荷重-沈下曲線を置く (前の曲線は置き換える)。</summary>
        internal static void AttachLinear(InputModel model,
            double stiffness_kN_per_mm = DefaultStiffness_kN_per_mm, double maxLoad_kN = DefaultMaxLoad_kN)
        {
            var soilPiles = model.PileLayoutItems.Select(p => p.SoilPileAt(model)).Where(s => s != null).Distinct().ToList();
            foreach (var soilPile in soilPiles)
                soilPile!.LoadDisplacements = Linear(stiffness_kN_per_mm, maxLoad_kN);
        }

        /// <summary>原点を通る直線の荷重-沈下曲線 (引抜き側も含む 3 点)。</summary>
        internal static ObservableCollection<VerticalLoadTransferMethod.LoadDisplacement> Linear(double stiffness_kN_per_mm, double maxLoad_kN)
            =>
            [
                new() { PileTopLoad = -maxLoad_kN, DD0s = -maxLoad_kN / stiffness_kN_per_mm },
                new() { PileTopLoad = 0.0, DD0s = 0.0 },
                new() { PileTopLoad = maxLoad_kN, DD0s = maxLoad_kN / stiffness_kN_per_mm },
            ];
    }
}
