namespace DeletionQueue.Core.Workflows;

public static class BooleanSignals
{
    // Unknown inputs cannot prove that one known true is the only true input.
    // Two known true inputs disprove exclusivity even with unavailable inputs.
    public static bool? ExactlyOne(IEnumerable<bool?> inputs)
    {
        var seenTrue = false;
        var seenUnknown = false;
        foreach (var input in inputs)
        {
            if (input is null) seenUnknown = true;
            else if (input == true)
            {
                if (seenTrue) return false;
                seenTrue = true;
            }
        }
        return seenUnknown ? null : seenTrue;
    }
}
