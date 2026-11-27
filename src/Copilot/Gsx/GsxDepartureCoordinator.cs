namespace Msfs2024Ai.Copilot.Gsx;

internal enum GsxDepartureAction
{
    Boarding,
    PrepareForDeparture,
    Deboarding
}

internal static class GsxDepartureCoordinator
{
    public static bool ShouldBlockPushbackClearance(
        bool gsxConnected,
        bool boardingRequested,
        bool boardingInProgress,
        bool boardingCompleted) =>
        gsxConnected
        && (boardingRequested || boardingInProgress)
        && !boardingCompleted;

    public static bool IsPushbackUnderway(
        bool onGround,
        bool parkingBrakeSet,
        double groundSpeedKnots) =>
        onGround && !parkingBrakeSet && groundSpeedKnots >= 0.1;

    public static bool EngineStartPhaseStarted(
        bool engineModeIgnStart,
        bool engine1StarterActive,
        bool engine2StarterActive,
        bool engine1FuelFlowDetected,
        bool engine2FuelFlowDetected,
        bool engine1Running,
        bool engine2Running) =>
        engineModeIgnStart
        || engine1StarterActive
        || engine2StarterActive
        || engine1FuelFlowDetected
        || engine2FuelFlowDetected
        || engine1Running
        || engine2Running;

    public static int? FindChoice(
        GsxMenuSnapshot menu,
        GsxDepartureAction action)
    {
        for (var index = 0; index < menu.Choices.Count; index++)
        {
            var value = Normalize(menu.Choices[index]);
            var match = action switch
            {
                GsxDepartureAction.Boarding =>
                    value.Contains("boarding")
                    && !value.Contains("deboarding")
                    && !IsBoardingProgressOption(value),
                GsxDepartureAction.PrepareForDeparture =>
                    value.Contains("prepare")
                    && value.Contains("departure")
                    && value.Contains("pushback"),
                GsxDepartureAction.Deboarding =>
                    (value.Contains("deboarding") || value.Contains("deboard"))
                    && (value.Contains("request")
                        || value.Contains("start")
                        || value.Contains("deboard")),
                _ => false
            };

            if (match)
            {
                return index;
            }
        }

        return null;
    }

    public static bool IsBoardingAlreadyUnderway(GsxMenuSnapshot menu) =>
        GsxPromptPolicy.IsRootServicesMenu(menu)
        && menu.Choices.Select(Normalize).Any(IsBoardingProgressOption);

    private static bool IsBoardingProgressOption(string choice) =>
        choice.StartsWith("boarding in progress", StringComparison.Ordinal)
        || choice.StartsWith("baggage loading in progress", StringComparison.Ordinal);

    private static string Normalize(string value) =>
        new string(value
                .ToLowerInvariant()
                .Where(character => char.IsLetterOrDigit(character)
                                    || char.IsWhiteSpace(character))
                .ToArray())
            .Replace("push back", "pushback");
}
