using System.Text.Json;
using Coanda.Core.FlowRuns;

namespace Coanda.Daemon.SystemSteps;

/// <summary>How a system step reads the answers an agent step of its flow recorded on the flow run.</summary>
public static class FlowRunAnswers
{
    /// <summary>
    /// The answer recorded by the latest visit of step <paramref name="step"/> that recorded one, with that
    /// visit's number counting from 1, or null when no visit of the step has recorded an answer. A system
    /// step's result is not an answer.
    /// </summary>
    public static (JsonElement Answer, int Visit)? Latest(FlowRun flowRun, string step)
    {
        (JsonElement Answer, int Visit)? latest = null;
        int visit = 0;
        foreach (FlowRunStepEntry entry in flowRun.Steps.Where(s => string.Equals(s.Step, step, StringComparison.Ordinal)))
        {
            visit++;
            if (entry.Answer is JsonElement answer)
            {
                latest = (answer, visit);
            }
        }

        return latest;
    }
}
