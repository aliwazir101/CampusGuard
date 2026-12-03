using CampusGuard.Infrastructure.AI.Anpr;
using CampusGuard.VisionWorker.Configuration;
using OpenCvSharp;

namespace CampusGuard.Tests;

public sealed class PlateShadowPreprocessingEnsembleTests
{
    [Fact]
    public void PreprocessingCreatesSixBgrVariants()
    {
        using var source = new Mat(new Size(160, 48), MatType.CV_8UC3, new Scalar(30, 30, 30));
        IReadOnlyList<PlateShadowPreprocessingVariant> variants =
            PlateShadowPreprocessing.Create(source);

        try
        {
            Assert.Equal(6, variants.Count);
            Assert.Equal(
                new[] { "original", "clahe", "gamma", "inverted", "adaptive", "tophat" },
                variants.Select(item => item.Name));
            Assert.All(variants, item => Assert.Equal(3, item.Image.Channels()));
        }
        finally
        {
            foreach (PlateShadowPreprocessingVariant variant in variants)
                variant.Dispose();
        }
    }

    [Fact]
    public void PreprocessingPreservesSourceDimensions()
    {
        using var source = new Mat(new Size(137, 29), MatType.CV_8UC3, new Scalar(20, 30, 40));
        IReadOnlyList<PlateShadowPreprocessingVariant> variants =
            PlateShadowPreprocessing.Create(source);

        try
        {
            Assert.All(variants, item =>
            {
                Assert.Equal(source.Width, item.Image.Width);
                Assert.Equal(source.Height, item.Image.Height);
            });
        }
        finally
        {
            foreach (PlateShadowPreprocessingVariant variant in variants)
                variant.Dispose();
        }
    }

    [Fact]
    public void GammaVariantBrightensDarkCrop()
    {
        using var source = new Mat(new Size(80, 32), MatType.CV_8UC3, new Scalar(35, 35, 35));
        IReadOnlyList<PlateShadowPreprocessingVariant> variants =
            PlateShadowPreprocessing.Create(source);

        try
        {
            double original = Cv2.Mean(variants.Single(item => item.Name == "original").Image).Val0;
            double gamma = Cv2.Mean(variants.Single(item => item.Name == "gamma").Image).Val0;
            Assert.True(gamma > original);
        }
        finally
        {
            foreach (PlateShadowPreprocessingVariant variant in variants)
                variant.Dispose();
        }
    }

    [Fact]
    public void InvertedVariantFlipsDarkBackground()
    {
        using var source = new Mat(new Size(80, 32), MatType.CV_8UC3, new Scalar(20, 20, 20));
        IReadOnlyList<PlateShadowPreprocessingVariant> variants =
            PlateShadowPreprocessing.Create(source);

        try
        {
            double inverted = Cv2.Mean(variants.Single(item => item.Name == "inverted").Image).Val0;
            Assert.True(inverted > 150);
        }
        finally
        {
            foreach (PlateShadowPreprocessingVariant variant in variants)
                variant.Dispose();
        }
    }

    [Fact]
    public void ExactAgreementSelectsPlate()
    {
        PlateShadowEnsembleDecision decision = PlateShadowEnsembleSelector.Select(new[]
        {
            Observation("original", "KQ5440", 0.61),
            Observation("clahe", "KQ5440", 0.73),
            Observation("gamma", "KO5440", 0.55)
        });

        Assert.Equal("KQ5440", decision.Text);
        Assert.Equal(2, decision.Votes);
        Assert.Equal("exact", decision.Mode);
    }

    [Fact]
    public void LoneHighConfidenceDigitIsRejected()
    {
        PlateShadowEnsembleDecision decision = PlateShadowEnsembleSelector.Select(new[]
        {
            Observation("original", "1", 0.99),
            Observation("clahe", "", 0.00)
        });

        Assert.Empty(decision.Text);
        Assert.Equal("no-consensus", decision.Mode);
    }

    [Fact]
    public void AllLetterHallucinationIsRejectedByDefault()
    {
        PlateShadowEnsembleDecision decision = PlateShadowEnsembleSelector.Select(new[]
        {
            Observation("original", "TOSAAD", 0.80),
            Observation("clahe", "TOSAAD", 0.82)
        });

        Assert.Empty(decision.Text);
    }

    [Fact]
    public void AgreementBelowAverageConfidenceIsRejected()
    {
        PlateShadowEnsembleDecision decision = PlateShadowEnsembleSelector.Select(
            new[]
            {
                Observation("original", "KQ5440", 0.10),
                Observation("clahe", "KQ5440", 0.20)
            },
            minimumVotes: 2,
            minimumAverageConfidence: 0.30);

        Assert.Empty(decision.Text);
    }

    [Fact]
    public void NearEditCharacterVoteResolvesThreeVariants()
    {
        PlateShadowEnsembleDecision decision = PlateShadowEnsembleSelector.Select(new[]
        {
            Observation("original", "BQE469", 0.70),
            Observation("clahe", "BOE469", 0.65),
            Observation("gamma", "BQE4G9", 0.62)
        });

        Assert.Equal("BQE469", decision.Text);
        Assert.Equal(3, decision.Votes);
        Assert.Equal("near-edit-vote", decision.Mode);
    }

    [Fact]
    public void NearEditVoteRequiresThreeDistinctVariants()
    {
        PlateShadowEnsembleDecision decision = PlateShadowEnsembleSelector.Select(new[]
        {
            Observation("original", "BQE469", 0.70),
            Observation("clahe", "BOE469", 0.65)
        });

        Assert.Empty(decision.Text);
    }

    [Fact]
    public void FailedVariantDoesNotCountAsVote()
    {
        PlateShadowEnsembleDecision decision = PlateShadowEnsembleSelector.Select(new[]
        {
            Observation("original", "KQ5440", 0.70),
            new PlateShadowVariantObservation(
                "clahe",
                "KQ5440",
                0.90,
                10,
                PlateShadowReadStatus.InferenceFailed),
            Observation("gamma", "KO5440", 0.60)
        });

        Assert.Empty(decision.Text);
    }

    [Fact]
    public void RecognitionSettingsEnableSafeEnsembleDefaults()
    {
        var settings = new RecognitionSettings();

        Assert.True(settings.AnprPaddleShadowPreprocessingEnsembleEnabled);
        Assert.Equal(2, settings.AnprPaddleShadowEnsembleMinimumVotes);
        Assert.Equal(0.25, settings.AnprPaddleShadowEnsembleMinimumAverageConfidence, 3);
        Assert.True(settings.AnprPaddleShadowEnsembleRequireLetterAndDigit);
    }

    private static PlateShadowVariantObservation Observation(
        string variant,
        string text,
        double confidence) =>
        new(variant, text, confidence, 10);
}
