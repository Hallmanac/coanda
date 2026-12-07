namespace Coanda.Core.FlowRuns;

/// <summary>One member a group visit entered: its step name and the agent that step names.</summary>
public sealed record GroupMember(string Step, string Agent);
