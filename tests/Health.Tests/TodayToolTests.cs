using System.Text.Json.Nodes;
using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Goals;
using Health.Medicines;
using Health.Routines;
using static Health.Tests.ToolHarness;

namespace Health.Tests;

/// <summary>read_today holds the goals, routines and medicines of the person and of nobody else; the tools that bring a routine or a medicine back never reach another person's row (DATA-03).</summary>
public class TodayToolTests
{
    private static async Task<(Guid Routine, Guid Medicine)> Fill(AppKit kit, Person person)
    {
        var routine = await RunAsync(kit, person, Svc<AddRoutine>(kit), new RoutineInput("Owners routine", [1, 2, 3, 4, 5, 6, 7]));
        var medicine = await RunAsync(kit, person, Svc<AddMedication>(kit), new MedicineInput("Owners medicine", ["08:00"]));
        Assert.True((await RunAsync(kit, person, Svc<SetGoal>(kit), new GoalInput("steps", "at_least", "8000"))).Ok);
        return (routine.Value, medicine.Value);
    }

    [Fact]
    public async Task Read_today_holds_the_own_goals_routines_and_medicines_and_none_of_others()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var owner = await AddAsync(kit, "Owner Example");
        var other = await AddAsync(kit, "Other Example", "admin");
        await Fill(kit, owner);

        var mine = await CallAsync(kit, owner, "read_today");
        Assert.False(mine.IsError);
        Assert.Single(P(mine.Body, "routines")!.AsArray());
        Assert.Single(P(mine.Body, "medicines")!.AsArray());
        Assert.Single(P(mine.Body, "goals")!.AsArray());

        var theirs = await CallAsync(kit, other, "read_today");
        Assert.False(theirs.IsError);
        Assert.Empty(P(theirs.Body, "routines")!.AsArray());
        Assert.Empty(P(theirs.Body, "medicines")!.AsArray());
        Assert.Empty(P(theirs.Body, "goals")!.AsArray());
        Assert.DoesNotContain("Owners", theirs.Body!.ToJsonString());
    }

    [Theory]
    [InlineData("member")]
    [InlineData("admin")]
    public async Task The_restore_tools_never_reach_another_persons_rows(string role)
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var owner = await AddAsync(kit, "Owner Example");
        var other = await AddAsync(kit, "Other Example", role);
        var (routine, medicine) = await Fill(kit, owner);
        Assert.True((await RunAsync(kit, owner, Svc<DeleteRoutine>(kit), routine)).Ok);
        Assert.True((await RunAsync(kit, owner, Svc<DeleteMedication>(kit), medicine)).Ok);

        Assert.Equal(ErrorKind.NotFound, (await RunAsync(kit, other, Svc<RestoreRoutine>(kit), routine)).Error!.Kind);
        Assert.Equal(ErrorKind.NotFound, (await RunAsync(kit, other, Svc<RestoreMedication>(kit), medicine)).Error!.Kind);
        // the door knows both as tools; whatever its gate says, the rows stay in the bin
        Assert.True((await CallAsync(kit, other, "restore_routine", new { id = routine })).IsError);
        Assert.True((await CallAsync(kit, other, "restore_medication", new { id = medicine })).IsError);
        Assert.Empty((await RunAsync(kit, owner, Svc<ListRoutines>(kit), default(None))).Value);
        Assert.Empty((await RunAsync(kit, owner, Svc<ListMedications>(kit), default(None))).Value);

        Assert.True((await RunAsync(kit, owner, Svc<RestoreRoutine>(kit), routine)).Ok);
        Assert.True((await RunAsync(kit, owner, Svc<RestoreMedication>(kit), medicine)).Ok);
    }
}
