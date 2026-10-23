using WEN.Audio.Contracts;
using TaskStatus = WEN.Audio.Contracts.TaskStatus;

namespace Unit;

/// <summary>任务状态机合法性（宪法 7.2）：非法转换必须拒绝。</summary>
public class TaskStateMachineTests
{
    [Theory]
    [InlineData(TaskStatus.Created, TaskStatus.Pending)]
    [InlineData(TaskStatus.Created, TaskStatus.Cancelled)]
    [InlineData(TaskStatus.Pending, TaskStatus.Accepted)]
    [InlineData(TaskStatus.Accepted, TaskStatus.Running)]
    [InlineData(TaskStatus.Running, TaskStatus.Completed)]
    [InlineData(TaskStatus.Running, TaskStatus.Failed)]
    [InlineData(TaskStatus.Running, TaskStatus.WaitingForUser)]
    [InlineData(TaskStatus.WaitingForUser, TaskStatus.Running)]
    [InlineData(TaskStatus.Running, TaskStatus.Interrupted)]
    [InlineData(TaskStatus.Interrupted, TaskStatus.Recoverable)]
    [InlineData(TaskStatus.Recoverable, TaskStatus.Running)]
    [InlineData(TaskStatus.Failed, TaskStatus.Recoverable)]
    public void LegalTransitions_Allowed(TaskStatus from, TaskStatus to)
    {
        Assert.True(TaskStateMachine.CanTransition(from, to));
    }

    [Theory]
    [InlineData(TaskStatus.Created, TaskStatus.Completed)]
    [InlineData(TaskStatus.Created, TaskStatus.Running)]
    [InlineData(TaskStatus.Pending, TaskStatus.Completed)]
    [InlineData(TaskStatus.Accepted, TaskStatus.Completed)]
    [InlineData(TaskStatus.Completed, TaskStatus.Running)]
    [InlineData(TaskStatus.Cancelled, TaskStatus.Running)]
    [InlineData(TaskStatus.WaitingForUser, TaskStatus.Completed)]
    public void IllegalTransitions_Rejected(TaskStatus from, TaskStatus to)
    {
        Assert.False(TaskStateMachine.CanTransition(from, to));
    }

    [Fact]
    public void TerminalStates_CannotAdvance()
    {
        Assert.True(TaskStateMachine.IsTerminal(TaskStatus.Completed));
        Assert.True(TaskStateMachine.IsTerminal(TaskStatus.Failed));
        Assert.True(TaskStateMachine.IsTerminal(TaskStatus.Cancelled));
        Assert.False(TaskStateMachine.CanTransition(TaskStatus.Completed, TaskStatus.Running));
    }

    [Fact]
    public void Idempotent_Replay_SameStatus_Allowed()
    {
        // 重复提交同一状态（幂等重放）不报错
        Assert.True(TaskStateMachine.CanTransition(TaskStatus.Running, TaskStatus.Running));
        Assert.False(TaskStateMachine.CanTransition(TaskStatus.Completed, TaskStatus.Completed));
    }

    [Fact]
    public void Claimable_OnlyCreatedOrPending()
    {
        Assert.True(TaskStateMachine.IsClaimable(TaskStatus.Created));
        Assert.True(TaskStateMachine.IsClaimable(TaskStatus.Pending));
        Assert.False(TaskStateMachine.IsClaimable(TaskStatus.Running));
        Assert.False(TaskStateMachine.IsClaimable(TaskStatus.Completed));
    }
}
