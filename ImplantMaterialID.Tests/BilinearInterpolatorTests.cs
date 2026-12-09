using System;
using ImplantMaterialID.Models;
using Xunit;

namespace ImplantMaterialID.Tests
{
    public class BilinearInterpolatorTests
    {
        // Irregularly spaced axes, like the real reference tables.
        private static readonly double[] Xs = { 4, 6, 10, 16 };
        private static readonly double[] Ys = { 0.6, 0.8, 1.4 };

        // Bilinear interpolation reproduces any function of the form a + bx + cy + dxy exactly,
        // so it makes a good oracle.
        private static double Bilinear(double x, double y) => 5 + 2 * x - 3 * y + 0.5 * x * y;

        private static double[,] BuildGrid(Func<double, double, double> f)
        {
            var grid = new double[Xs.Length, Ys.Length];
            for (int i = 0; i < Xs.Length; i++)
                for (int j = 0; j < Ys.Length; j++)
                    grid[i, j] = f(Xs[i], Ys[j]);
            return grid;
        }

        [Fact]
        public void GridPoints_AreReproducedExactly()
        {
            var grid = BuildGrid((x, y) => x * 1000 + y * 10);

            for (int i = 0; i < Xs.Length; i++)
                for (int j = 0; j < Ys.Length; j++)
                {
                    var r = BilinearInterpolator.Interpolate(Xs, Ys, grid, Xs[i], Ys[j]);
                    Assert.Equal(grid[i, j], r.Value);
                    Assert.False(r.XClamped || r.YClamped);
                }
        }

        [Theory]
        [InlineData(5.0, 0.7)]
        [InlineData(7.3, 1.1)]
        [InlineData(15.9, 0.61)]
        [InlineData(4.0, 1.4)]
        public void BetweenGridPoints_ReproducesBilinearFunction(double x, double y)
        {
            var grid = BuildGrid(Bilinear);

            var r = BilinearInterpolator.Interpolate(Xs, Ys, grid, x, y);

            Assert.Equal(Bilinear(x, y), r.Value, 9);
            Assert.False(r.XClamped || r.YClamped);
        }

        [Fact]
        public void CentreOfCell_IsAverageOfItsFourCorners()
        {
            var grid = new double[2, 2] { { 1, 2 }, { 3, 100 } };

            var r = BilinearInterpolator.Interpolate(new[] { 0.0, 1.0 }, new[] { 0.0, 1.0 }, grid, 0.5, 0.5);

            Assert.Equal((1 + 2 + 3 + 100) / 4.0, r.Value, 12);
        }

        [Fact]
        public void BelowRangeInX_IsClampedToFirstGridValue()
        {
            var grid = BuildGrid(Bilinear);

            var r = BilinearInterpolator.Interpolate(Xs, Ys, grid, 2.0, 0.8);

            Assert.Equal(Bilinear(4, 0.8), r.Value, 9);
            Assert.True(r.XClamped);
            Assert.False(r.YClamped);
        }

        [Fact]
        public void AboveRangeInY_IsClampedToLastGridValue()
        {
            var grid = BuildGrid(Bilinear);

            var r = BilinearInterpolator.Interpolate(Xs, Ys, grid, 7.0, 2.0);

            Assert.Equal(Bilinear(7, 1.4), r.Value, 9);
            Assert.False(r.XClamped);
            Assert.True(r.YClamped);
        }

        [Fact]
        public void OutsideBothAxes_ClampsToCorner()
        {
            var grid = BuildGrid(Bilinear);

            var r = BilinearInterpolator.Interpolate(Xs, Ys, grid, 100, 0.1);

            Assert.Equal(Bilinear(16, 0.6), r.Value, 9);
            Assert.True(r.XClamped);
            Assert.True(r.YClamped);
        }

        [Fact]
        public void ExactlyOnEdge_IsNotClamped()
        {
            var grid = BuildGrid(Bilinear);

            var r = BilinearInterpolator.Interpolate(Xs, Ys, grid, 16, 0.6);

            Assert.False(r.XClamped || r.YClamped);
        }

        [Fact]
        public void NullArguments_Throw()
        {
            var grid = BuildGrid(Bilinear);
            Assert.Throws<ArgumentNullException>(() => BilinearInterpolator.Interpolate(null, Ys, grid, 5, 1));
            Assert.Throws<ArgumentNullException>(() => BilinearInterpolator.Interpolate(Xs, null, grid, 5, 1));
            Assert.Throws<ArgumentNullException>(() => BilinearInterpolator.Interpolate(Xs, Ys, null, 5, 1));
        }

        [Fact]
        public void MismatchedGridShape_Throws()
        {
            var grid = new double[Xs.Length, Ys.Length + 1];
            Assert.Throws<ArgumentException>(() => BilinearInterpolator.Interpolate(Xs, Ys, grid, 5, 1));
        }
    }
}
