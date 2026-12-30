using AugurACT.Core.Encounters;

namespace AugurACT.Core.Tests;

public class UntoldStagesTests
{
    private const long T0 = 1797945000;
    private const string Untold = "Keramos Caverns: Primordial Strata [Untold Heroic]";

    private static string Line(long offset, string body) => $"({T0 + offset})[Tue Dec 22 21:10:00 2026] {body}";

    private static UntoldStages Read(params (long Offset, string Body)[] lines)
    {
        var stages = new UntoldStages();
        var reader = stages.NewReader();
        foreach (var (offset, body) in lines)
        {
            reader.Feed(Line(offset, body));
        }

        return stages;
    }

    [Fact]
    public void TheCommittedStageHoldsForTheZoneAfterIt()
    {
        var stages = Read(
            (0, $"You have entered {Untold}."),
            (20, @"\aNPC 108068 Porcelayne the Poppet Master:Porcelayne the Poppet Master\/a says, ""Do you commit to stage 2, poppets?"""),
            (25, @"\#FF0DF9The decision is unanimous! The stage has been set to 2!"));

        Assert.Null(stages.StageAt(Untold, T0 + 10));
        Assert.Equal(2, stages.StageAt(Untold, T0 + 600));
        Assert.Equal($"{Untold} (Stages 1-5)", stages.Label(Untold, T0 + 600));
        Assert.Equal("Keramos Caverns", stages.Label("Keramos Caverns", T0 + 600));
    }

    [Theory]
    [InlineData(1, 5, "Stages 1-5")]
    [InlineData(5, 5, "Stages 1-5")]
    [InlineData(6, 5, "Stages 6-10")]
    [InlineData(23, 5, "Stages 21-25")]
    [InlineData(20, 20, "Stages 1-20")]
    [InlineData(21, 20, "Stages 21-40")]
    [InlineData(3, 1, "Stage 3")]
    public void StagesAreGroupedIntoBands(int stage, int bandSize, string band)
    {
        Assert.Equal($"{Untold} ({band})", UntoldStages.WithBand(Untold, stage, bandSize));
    }

    [Fact]
    public void FightsOfOneBandShareTheirZone()
    {
        var stages = Read(
            (0, $"You have entered {Untold}."),
            (25, @"\#FF0DF9The decision is unanimous! The stage has been set to 2!"),
            (3000, $"You use a zone reset charge to reset your entrance timer for {Untold}."),
            (3100, $"You have entered {Untold}."),
            (3120, @"\#FF0DF9The decision is unanimous! The stage has been set to 4!"),
            (6000, $"You use a zone reset charge to reset your entrance timer for {Untold}."),
            (6100, $"You have entered {Untold}."),
            (6120, @"\#FF0DF9The decision is unanimous! The stage has been set to 6!"));

        Assert.Equal(stages.Label(Untold, T0 + 100), stages.Label(Untold, T0 + 3200));
        Assert.Equal($"{Untold} (Stages 6-10)", stages.Label(Untold, T0 + 6200));
        Assert.Equal(4, stages.StageAt(Untold, T0 + 3200));
    }

    [Fact]
    public void ReenteringTheInstanceKeepsItsStage()
    {
        var stages = Read(
            (0, $"You have entered {Untold}."),
            (25, @"\#FF0DF9The decision is unanimous! The stage has been set to 1!"),
            (40, "You have entered Keramos Caverns."),
            (300, $"You have entered {Untold}."));

        Assert.Equal(1, stages.StageAt(Untold, T0 + 900));
    }

    [Fact]
    public void AResetChargeClearsTheStageUntilTheNextCommit()
    {
        var stages = Read(
            (0, $"You have entered {Untold}."),
            (25, @"\#FF0DF9The decision is unanimous! The stage has been set to 1!"),
            (3000, $"You use a zone reset charge to reset your entrance timer for {Untold}."),
            (3100, $"You have entered {Untold}."),
            (3120, @"\#FF0DF9The decision is unanimous! The stage has been set to 3!"));

        Assert.Equal(1, stages.StageAt(Untold, T0 + 2000));
        Assert.Null(stages.StageAt(Untold, T0 + 3110));
        Assert.Equal(3, stages.StageAt(Untold, T0 + 4000));
    }

    [Fact]
    public void TheSameLinesReadAgainChangeNothing()
    {
        var stages = new UntoldStages();
        string[] lines =
        {
            Line(0, $"You have entered {Untold}."),
            Line(25, @"\#FF0DF9The decision is unanimous! The stage has been set to 4!"),
        };

        Assert.True(lines.Select(stages.NewReader().Feed).ToList().Last());
        Assert.False(lines.Select(stages.NewReader().Feed).ToList().Last());
        Assert.Equal(4, stages.StageAt(Untold, T0 + 100));
    }

    [Fact]
    public void AStageLineBeforeAnyZoneIsIgnored()
    {
        var stages = Read((25, @"\#FF0DF9The decision is unanimous! The stage has been set to 5!"));

        Assert.Null(stages.StageAt(Untold, T0 + 100));
    }
}
