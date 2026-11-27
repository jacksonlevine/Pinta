using Cairo;
using NUnit.Framework;

namespace Pinta.Core.Tests;

[TestFixture]
internal sealed class LayerResamplingTests
{
	[TestCase (ResamplingMode.NearestNeighbor, false)]
	[TestCase (ResamplingMode.Bilinear, true)]
	public void CommittingAScaledLayerUsesItsResamplingMode (ResamplingMode mode, bool blendsPixels)
	{
		using ImageSurface source = new (Format.Argb32, 2, 1);
		using (Context paint = new (source)) {
			paint.SetSourceColor (Color.Blue);
			paint.Paint ();
			paint.SetSourceColor (Color.Red);
			paint.Rectangle (0, 0, 1, 1);
			paint.Fill ();
		}

		Layer selection = new (source) { TransformFilter = mode.ToCairoFilter () };
		selection.Transform.Scale (4, 1);

		using ImageSurface destination = new (Format.Argb32, 8, 1);
		using Context commit = new (destination);
		selection.DrawWithOperator (commit, Operator.Source);

		destination.Flush ();
		ColorBgra edgePixel = destination.GetReadOnlyPixelData ()[3];
		Assert.That (edgePixel.R, Is.GreaterThan (0));
		Assert.That (edgePixel.B > 0, Is.EqualTo (blendsPixels));
	}

	[TestCase (null, true)]
	[TestCase (Filter.Good, true)]
	[TestCase (Filter.Bilinear, false)]
	public void CommittingADownscaledLayerWithGoodPreservesDefaultFiltering (Filter? filter, bool samplesEdgePixel)
	{
		using ImageSurface source = new (Format.Argb32, 8, 1);
		using (Context paint = new (source)) {
			paint.SetSourceColor (Color.Red);
			paint.Rectangle (0, 0, 1, 1);
			paint.Fill ();
		}

		Layer selection = new (source) { TransformFilter = filter };
		selection.Transform.Scale (0.25, 1);

		using ImageSurface destination = new (Format.Argb32, 2, 1);
		using Context commit = new (destination);
		selection.DrawWithOperator (commit, Operator.Source);

		destination.Flush ();
		Assert.That (destination.GetReadOnlyPixelData ()[0].R > 0, Is.EqualTo (samplesEdgePixel));
	}
}
