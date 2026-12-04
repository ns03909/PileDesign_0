using Microsoft.VisualStudio.TestTools.UnitTesting;
using PileDesign.FEM;
using PileDesign.Models.InputData;
using PileDesign.Output;
using System.Text.RegularExpressions;
using System.Windows.Media.Media3D;

namespace TestProject1
{
    [TestClass]
    public class ReportChartElevationTests
    {
        [TestMethod]
        [DataRow(-5.5, 1.0)]
        [DataRow(-6.5, 0.0)]
        [DataRow(3.0, 1.5)]
        public void ResponseElevations_UseAbsoluteNodeZ(double jointZ, double deltaZc)
        {
            var pile = new PileLayoutDataItem { Z = jointZ, FoundationBeamDeltaZc = deltaZc };
            double headZ = pile.PileHeadZ;
            pile.PileNodes =
            [
                new Node { Coord = new Point3D(0, 0, headZ) },
                new Node { Coord = new Point3D(0, 0, headZ - 11.5) },
                new Node { Coord = new Point3D(0, 0, headZ - 26.2) },
            ];

            var elevations = WordDocument.BuildPileDiagramElevations(pile);
            CollectionAssert.AreEqual(new[] { headZ, headZ - 11.5, headZ - 11.5, headZ - 26.2 }, elevations);
            Assert.AreEqual(pile.PileNodes[0].Coord.Z, elevations[0], "限界線と同じ絶対標高で始まること");
            Assert.AreEqual(pile.PileNodes[^1].Coord.Z, elevations[^1], "杭先端が絶対標高で描かれること");
            Assert.AreEqual(2 * (pile.PileNodes.Count - 1), elevations.Count, "各要素端の応答に対応する点数を維持すること");

            pile.Z += 10;
            CollectionAssert.AreEqual(elevations, WordDocument.BuildPileDiagramElevations(pile),
                "解析節点が同じなら接合節点Zの変更で描画高さが変わらないこと");
        }

        [TestMethod]
        public void SingleElementAndEmptyPile_KeepTheirNodeCounts()
        {
            var pile = new PileLayoutDataItem();
            Assert.AreEqual(0, WordDocument.BuildPileDiagramElevations(pile).Count);
            pile.PileNodes =
            [
                new Node { Coord = new Point3D(0, 0, -6.5) },
                new Node { Coord = new Point3D(0, 0, -32.7) },
            ];
            CollectionAssert.AreEqual(new[] { -6.5, -32.7 }, WordDocument.BuildPileDiagramElevations(pile));
        }

        [TestMethod]
        public void AllReportPileDiagramPaths_UseTheAbsoluteElevationBuilder()
        {
            string source = TestSource.Read("Graphics_r1", "Output", "WordDocument.Charts.cs");
            Assert.AreEqual(3, Regex.Matches(source, @"\bBuildPileDiagramElevations\(pli\)").Count,
                "最大応答・杭別・重ね描きの3経路が同じ高さ基準を使うこと");
            Assert.IsFalse(Regex.IsMatch(source, @"-\s*pli\.Z\s*\+|Coord\.Z\s*-\s*pli\.Z"),
                "絶対標高から接合節点Zを差し引く処理を戻さないこと");
        }
    }
}
