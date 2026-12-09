using ImplantMaterialID.Models;
using Xunit;

namespace ImplantMaterialID.Tests
{
    public class MaterialClassificationResultTests
    {
        private static MaterialClassificationResult Make(LikelyMaterial material, params string[] warnings)
        {
            var r = new MaterialClassificationResult { Material = material };
            r.Warnings.AddRange(warnings);
            return r;
        }

        [Fact]
        public void MaterialWithoutWarnings_IsHighConfidence()
        {
            var r = Make(LikelyMaterial.Titanium);

            Assert.Equal(ResultConfidence.High, r.Confidence);
            Assert.False(r.HasWarnings);
            Assert.Equal("Titanium", r.Headline);
            Assert.Equal("Clear result", r.ConfidenceLabel);
            Assert.Contains("clearly on the titanium side", r.Explanation);
        }

        [Fact]
        public void MaterialWithWarnings_IsReviewRecommended()
        {
            var r = Make(LikelyMaterial.StainlessSteel, "grey zone");

            Assert.Equal(ResultConfidence.ReviewRecommended, r.Confidence);
            Assert.True(r.HasWarnings);
            Assert.Equal("Stainless steel", r.Headline);
            Assert.Equal("Result flagged", r.ConfidenceLabel);
            Assert.Contains("points to stainless steel", r.Explanation);
        }

        [Fact]
        public void Indeterminate_IsInconclusiveRegardlessOfWarnings()
        {
            foreach (var r in new[] { Make(LikelyMaterial.Indeterminate), Make(LikelyMaterial.Indeterminate, "outside range") })
            {
                Assert.Equal(ResultConfidence.Inconclusive, r.Confidence);
                Assert.Equal("Unable to determine", r.Headline);
                Assert.Equal("Outside the range of either metal", r.ConfidenceLabel);
                Assert.Contains("outside the range measured for both", r.Explanation);
            }
        }

        [Theory]
        [InlineData(LikelyMaterial.StainlessSteel, "Stainless steel")]
        [InlineData(LikelyMaterial.Titanium, "Titanium")]
        [InlineData(LikelyMaterial.Indeterminate, "Indeterminate")]
        public void Display_GivesPlainLanguageName(LikelyMaterial material, string expected)
        {
            Assert.Equal(expected, MaterialClassificationResult.Display(material));
        }

        [Theory]
        [InlineData(13000, 12000, "Stainless steel")]
        [InlineData(12000, 12000, "Titanium")]
        [InlineData(9000, 12000, "Titanium")]
        public void SideOfCutoffText_FollowsTheCutoff(double metric, double cutoff, string expected)
        {
            var r = new MaterialClassificationResult { MetricHu = metric, CutoffHu = cutoff };

            Assert.Equal(expected, r.SideOfCutoffText);
        }
    }
}
