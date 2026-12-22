using Base.Service;
using Health.Entries;
using Health.Goals;
using Health.Medicines;
using Health.Routines;
using Health.Workouts;
using static Health.Tests.ToolHarness;

namespace Health.Tests;

/// <summary>
/// The owner's rule: what a tool overwrites without a kept earlier state is Dangerous, so it always asks and can never be freed. What one press sets back stays routine.
/// </summary>
public class DangerTests
{
    [Fact]
    public async Task What_is_overwritten_without_a_kept_state_is_dangerous_and_a_state_one_press_sets_back_is_routine()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        static Danger Of<TIn, TOut>(Service<TIn, TOut> s) => s.Info.Danger;

        Assert.Equal(Danger.Dangerous, Of(Svc<UpdateEntry>(kit)));
        Assert.Equal(Danger.Dangerous, Of(Svc<UpdateWorkout>(kit)));
        Assert.Equal(Danger.Dangerous, Of(Svc<UpdateMedication>(kit)));
        Assert.Equal(Danger.Dangerous, Of(Svc<UpdateRoutine>(kit)));
        Assert.Equal(Danger.Dangerous, Of(Svc<SetGoal>(kit)));
        Assert.Equal(Danger.Dangerous, Of(Svc<SetWorkoutGoal>(kit)));

        Assert.Equal(Danger.Routine, Of(Svc<RecordIntake>(kit)));
        Assert.Equal(Danger.Routine, Of(Svc<TickRoutine>(kit)));
        Assert.Equal(Danger.Routine, Of(Svc<UntickRoutine>(kit)));
        Assert.Equal(Danger.Routine, Of(Svc<AddEntry>(kit)));
    }
}
