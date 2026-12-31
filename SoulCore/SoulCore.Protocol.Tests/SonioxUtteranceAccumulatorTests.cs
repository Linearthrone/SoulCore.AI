using SoulCore.Host.Voice;

namespace SoulCore.Protocol.Tests;

using Token = SonioxUtteranceAccumulator.Token;

/// <summary>
/// One spoken turn must become one chat turn. Soniox streams several finals per
/// sentence, so the accumulator holds them until the endpoint marker, a quiet gap,
/// or an explicit flush (push-to-talk release / call end).
/// </summary>
public class SonioxUtteranceAccumulatorTests
{
    private static readonly DateTimeOffset T0 =
        new(2026, 12, 30, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Ingest_FinalsWithoutEndpoint_EmitsNoUtterance()
    {
        var acc = new SonioxUtteranceAccumulator();

        var first = acc.Ingest(new[] { new Token("Hey", true) }, T0);
        var second = acc.Ingest(new[] { new Token(" there", true) }, T0.AddMilliseconds(200));

        Assert.Null(first.Utterance);
        Assert.Null(second.Utterance);
        Assert.True(acc.HasPendingText);
    }

    [Fact]
    public void Ingest_EndpointMarker_EmitsOneUtteranceOfAllFinals()
    {
        var acc = new SonioxUtteranceAccumulator();

        acc.Ingest(new[] { new Token("Can you", true) }, T0);
        acc.Ingest(new[] { new Token(" check the", true) }, T0.AddMilliseconds(150));
        var update = acc.Ingest(
            new[]
            {
                new Token(" build?", true),
                new Token(SonioxUtteranceAccumulator.EndpointMarker, true)
            },
            T0.AddMilliseconds(300));

        Assert.Equal("Can you check the build?", update.Utterance);
        Assert.Null(update.Partial);
        Assert.False(acc.HasPendingText);
    }

    [Fact]
    public void Ingest_EndpointMarker_NeverAppearsInTheUtteranceText()
    {
        var acc = new SonioxUtteranceAccumulator();

        var update = acc.Ingest(
            new[]
            {
                new Token("done", true),
                new Token(SonioxUtteranceAccumulator.StreamFinishedMarker, true)
            },
            T0);

        Assert.Equal("done", update.Utterance);
    }

    [Fact]
    public void Ingest_SecondUtterance_DoesNotRepeatTheFirst()
    {
        var acc = new SonioxUtteranceAccumulator();

        acc.Ingest(
            new[] { new Token("first", true), new Token(SonioxUtteranceAccumulator.EndpointMarker, true) },
            T0);
        var second = acc.Ingest(
            new[] { new Token("second", true), new Token(SonioxUtteranceAccumulator.EndpointMarker, true) },
            T0.AddSeconds(5));

        Assert.Equal("second", second.Utterance);
    }

    [Fact]
    public void Ingest_NonFinalTokens_PreviewIncludesFinalsSoFar()
    {
        var acc = new SonioxUtteranceAccumulator();

        acc.Ingest(new[] { new Token("Open the", true) }, T0);
        var update = acc.Ingest(new[] { new Token(" pro", false) }, T0.AddMilliseconds(100));

        Assert.Equal("Open the pro", update.Partial);
        Assert.Null(update.Utterance);
    }

    [Fact]
    public void Ingest_NonFinalOnly_DoesNotStartTheSilenceClock()
    {
        var acc = new SonioxUtteranceAccumulator();

        acc.Ingest(new[] { new Token("maybe", false) }, T0);

        Assert.Null(acc.LastFinalAt);
        Assert.Null(acc.TakeIfSilent(T0.AddMinutes(1)));
    }

    [Fact]
    public void Flush_ReturnsPendingFinals_ForPushToTalkRelease()
    {
        var acc = new SonioxUtteranceAccumulator();
        acc.Ingest(new[] { new Token("ship it", true) }, T0);

        Assert.Equal("ship it", acc.Flush());
        Assert.False(acc.HasPendingText);
    }

    [Fact]
    public void Flush_WithNothingPending_ReturnsNull()
    {
        var acc = new SonioxUtteranceAccumulator();

        Assert.Null(acc.Flush());
    }

    [Fact]
    public void TakeIfSilent_BeforeTimeout_HoldsTheUtterance()
    {
        var acc = new SonioxUtteranceAccumulator(TimeSpan.FromMilliseconds(1000));
        acc.Ingest(new[] { new Token("still talking", true) }, T0);

        Assert.Null(acc.TakeIfSilent(T0.AddMilliseconds(900)));
        Assert.True(acc.HasPendingText);
    }

    [Fact]
    public void TakeIfSilent_AfterTimeout_ClosesTheUtterance()
    {
        var acc = new SonioxUtteranceAccumulator(TimeSpan.FromMilliseconds(1000));
        acc.Ingest(new[] { new Token("that is all", true) }, T0);

        Assert.Equal("that is all", acc.TakeIfSilent(T0.AddMilliseconds(1000)));
        Assert.Null(acc.TakeIfSilent(T0.AddMinutes(1)));
    }

    [Fact]
    public void TakeIfSilent_NonFinalActivityResetsTheClock()
    {
        var acc = new SonioxUtteranceAccumulator(TimeSpan.FromMilliseconds(1000));
        acc.Ingest(new[] { new Token("one", true) }, T0);
        acc.Ingest(new[] { new Token(" tw", false) }, T0.AddMilliseconds(900));

        Assert.Null(acc.TakeIfSilent(T0.AddMilliseconds(1200)));
        Assert.True(acc.HasPendingText);
        Assert.Equal("one", acc.TakeIfSilent(T0.AddMilliseconds(1900)));
    }

    [Fact]
    public void TakeIfSilent_NewFinalResetsTheClock()
    {
        var acc = new SonioxUtteranceAccumulator(TimeSpan.FromMilliseconds(1000));
        acc.Ingest(new[] { new Token("one", true) }, T0);
        acc.Ingest(new[] { new Token(" two", true) }, T0.AddMilliseconds(900));

        Assert.Null(acc.TakeIfSilent(T0.AddMilliseconds(1200)));
        Assert.Equal("one two", acc.TakeIfSilent(T0.AddMilliseconds(1900)));
    }

    [Fact]
    public void Ingest_EndpointWithNoSpeech_EmitsNothing()
    {
        var acc = new SonioxUtteranceAccumulator();

        var update = acc.Ingest(
            new[] { new Token(SonioxUtteranceAccumulator.EndpointMarker, true) },
            T0);

        Assert.Null(update.Utterance);
        Assert.Null(update.Partial);
    }

    [Fact]
    public void Ingest_EmptyTokenList_IsANoOp()
    {
        var acc = new SonioxUtteranceAccumulator();

        var update = acc.Ingest(Array.Empty<Token>(), T0);

        Assert.Null(update.Utterance);
        Assert.Null(update.Partial);
    }

    [Theory]
    [InlineData("<end>", true)]
    [InlineData("<fin>", true)]
    [InlineData(" <end> ", true)]
    [InlineData("end", false)]
    [InlineData("the end", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsTurnMarker_MatchesOnlySonioxMarkers(string? text, bool expected) =>
        Assert.Equal(expected, SonioxUtteranceAccumulator.IsTurnMarker(text));

    [Fact]
    public void Constructor_NonPositiveTimeout_FallsBackToTheDefault()
    {
        var acc = new SonioxUtteranceAccumulator(TimeSpan.Zero);

        Assert.Equal(SonioxUtteranceAccumulator.DefaultSilenceTimeout, acc.SilenceTimeout);
    }
}
