namespace Msfs2024Ai.Copilot.Gsx;

internal static class GsxPromptPolicy
{
    public static bool IsRootServicesMenu(GsxMenuSnapshot menu)
    {
        if (menu.IsEmpty)
        {
            return false;
        }

        var title = Normalize(menu.Title);
        if (title.StartsWith("activate services", StringComparison.Ordinal))
        {
            return true;
        }

        var rootChoiceCount = menu.Choices
            .Select(Normalize)
            .Count(choice =>
                choice.Contains("request boarding")
                || choice.Contains("request deboarding")
                || choice.Contains("request catering")
                || choice.Contains("request refueling")
                || choice.Contains("prepare for pushback")
                || choice.Contains("customize this parking position"));

        return rootChoiceCount >= 3;
    }

    public static bool IsPushbackDirectionMenu(GsxMenuSnapshot menu)
    {
        if (menu.IsEmpty)
        {
            return false;
        }

        var title = Normalize(menu.Title);
        if (!title.Contains("pushback direction") && !title.Contains("select pushback route"))
        {
            return false;
        }

        return menu.Choices
            .Select(Normalize)
            .Any(choice =>
                choice.Contains("nose left")
                || choice.Contains("nose right")
                || choice.Contains("tail left")
                || choice.Contains("tail right")
                || choice.Contains("pushback left")
                || choice.Contains("pushback right")
                || choice.Contains("straight pushback")
                || choice.EndsWith(" gsx choice", StringComparison.Ordinal));
    }

    public static int? FindAttachPushbackTugConfirmation(GsxMenuSnapshot menu)
    {
        if (menu.IsEmpty
            || !Normalize(menu.Title).Contains("attach pushback tug now"))
        {
            return null;
        }

        for (var index = 0; index < menu.Choices.Count; index++)
        {
            if (Normalize(menu.Choices[index]) is "yes" or "yes gsx choice")
            {
                return index;
            }
        }

        return null;
    }

    public static int? FindFullFlightBoardingReply(GsxMenuSnapshot menu)
    {
        var title = Normalize(menu.Title);
        var desired = title switch
        {
            "do you want to board crew" => "both",
            "attach pushback tug now" => "no",
            _ => null
        };
        if (desired != null)
        {
            for (var index = 0; index < menu.Choices.Count; index++)
            {
                var choice = Normalize(menu.Choices[index]);
                if (choice == desired || choice == $"{desired} gsx choice") return index;
            }
            return null;
        }

        return FindFullFlightDepartureHandler(menu);
    }

    public static int? FindFullFlightDepartureHandler(GsxMenuSnapshot menu)
    {
        if (Normalize(menu.Title) is not ("select handling operator" or "select ground handler" or "select ground handling operator"))
            return null;

        int? firstOperator = null;
        for (var index = 0; index < menu.Choices.Count; index++)
        {
            var choice = Normalize(menu.Choices[index]);
            if (choice.Length == 0 || choice is "back" or "cancel" or "exit" or "next page"
                or "previous page" or "more options") continue;
            if (choice.EndsWith(" gsx choice", StringComparison.Ordinal)) return index;
            firstOperator ??= index;
        }
        return firstOperator;
    }

    public static bool IsStraightPushback(string choice) =>
        Normalize(choice).Contains("straight pushback");

    public static int? FindFullFlightPushbackRoute(GsxMenuSnapshot menu)
    {
        if (!IsPushbackDirectionMenu(menu)) return null;
        int? fixedRoute = null;
        int? straightRoute = null;
        for (var index = 0; index < menu.Choices.Count; index++)
        {
            var choice = Normalize(menu.Choices[index]);
            if (choice.Contains("quickedit") || choice.Contains("quick edit") || choice.Contains("pull")
                || choice.Contains("customize") || choice.Contains("cancel") || choice.Contains("no pushback"))
                continue;
            if (IsStraightPushback(choice))
                straightRoute ??= index;
            else if (choice.EndsWith(" gsx choice", StringComparison.Ordinal))
                return index;
            else if (choice.Contains("nose left") || choice.Contains("nose right")
                || choice.Contains("tail left") || choice.Contains("tail right")
                || choice.Contains("pushback left") || choice.Contains("pushback right"))
                fixedRoute ??= index;
        }
        return fixedRoute ?? straightRoute;
    }

    public static int? FindFullFlightStopPushback(GsxMenuSnapshot menu)
    {
        for (var index = 0; index < menu.Choices.Count; index++)
            if (Normalize(menu.Choices[index]) is "stop pushback" or "stop pushback here"
                or "stop here and complete pushback procedure")
                return index;
        return null;
    }

    public static bool RequestsParkingBrakeRelease(string status) =>
        Normalize(status).Replace(" your ", " ").Replace(" the ", " ").Contains("release parking brake");

    public static bool RequestsBoardingDoorClosure(string status) =>
        Normalize(status) is "gsx waiting for your action close door 1l" or "waiting for your action close door 1l";

    public static bool RequestsParkingBrakeSet(string status) =>
        Normalize(status).Replace(" your ", " ").Replace(" the ", " ").Contains("set parking brake");

    public static bool DefersEngineStartUntilPushbackEnds(string status)
    {
        var text = Normalize(status);
        return text.Contains("for engine start until pushback completed") && text.Contains("brakes set");
    }

    public static int? FindFullFlightDeicingReply(GsxMenuSnapshot menu)
    {
        if (Normalize(menu.Title) != "ice warning do you request the de icing treatment") return null;
        for (var index = 0; index < menu.Choices.Count; index++)
            if (Normalize(menu.Choices[index]) is "no gsx choice" or "yes gsx choice"
                or "no gsx default choice" or "yes gsx default choice")
                return index;
        return null;
    }

    public static int? FindKeepPushbackAction(GsxMenuSnapshot menu)
    {
        if (Normalize(menu.Title) != "interrupt pushback" || menu.Choices.Count != 2
            || !menu.Choices.Any(choice => Normalize(choice) is "yes" or "yes gsx choice" or "yes gsx default choice"))
            return null;
        for (var index = 0; index < menu.Choices.Count; index++)
            if (Normalize(menu.Choices[index]) is "no" or "no gsx choice" or "no gsx default choice") return index;
        return null;
    }

    public static int? FindContinuePushbackAction(GsxMenuSnapshot menu)
    {
        if (menu.IsEmpty || !IsRootServicesMenu(menu))
        {
            return null;
        }

        for (var index = 0; index < menu.Choices.Count; index++)
        {
            if (string.Equals(
                    Normalize(menu.Choices[index]),
                    "continue pushback",
                    StringComparison.Ordinal))
            {
                return index;
            }
        }

        return null;
    }

    public static int? FindPushbackDirectionAction(GsxMenuSnapshot menu)
    {
        if (Normalize(menu.Title) != "interrupt pushback") return null;
        for (var index = 0; index < menu.Choices.Count; index++)
            if (Normalize(menu.Choices[index]) == "select pushback direction") return index;
        return null;
    }

    public static bool RequiresGoodEngineStartMenu(IReadOnlyList<string> statusLines)
    {
        var status = string.Join(" ", statusLines).ToLowerInvariant();
        return status.Contains("good engine start")
               && (status.Contains("waiting") || status.Contains("confirm"));
    }

    public static bool ConfirmsGroundCrewClear(string status) =>
        Normalize(status) is "gsx left is clear right is clear" or "left is clear right is clear";

    public static bool IsWaitingForEngineStart(GsxMenuSnapshot menu) =>
        Normalize(menu.Title) == "interrupt pushback"
        && menu.Choices.Any(choice => Normalize(choice) == "engines not started call you back later");

    public static int? FindGoodEngineStartConfirmation(GsxMenuSnapshot menu)
    {
        for (var index = 0; index < menu.Choices.Count; index++)
        {
            var value = Normalize(menu.Choices[index]);
            if (value.Contains("good engine start")
                || value.Contains("engine start is good")
                || value.Contains("confirm engine start"))
            {
                return index;
            }
        }

        return null;
    }

    public static bool CanAnswerGoodEngineStart(
        bool promptPending,
        IReadOnlyList<string> currentNotifications,
        GsxMenuSnapshot menu) =>
        promptPending
        && RequiresGoodEngineStartMenu(currentNotifications)
        && FindGoodEngineStartConfirmation(menu).HasValue;

    public static bool CanSubmitRemoteChoice(
        bool menuOpen,
        GsxMenuSnapshot menu,
        int choiceIndex) =>
        menuOpen
        && !menu.IsEmpty
        && !IsRootServicesMenu(menu)
        && choiceIndex >= 0
        && choiceIndex < menu.Choices.Count;

    public static int? FindMatchingChoice(
        GsxMenuSnapshot menu,
        string expectedTitle,
        string expectedChoice)
    {
        if (menu.IsEmpty
            || !string.Equals(
                Normalize(menu.Title),
                Normalize(expectedTitle),
                StringComparison.Ordinal))
        {
            return null;
        }

        var normalizedChoice = Normalize(expectedChoice);
        for (var index = 0; index < menu.Choices.Count; index++)
        {
            if (string.Equals(
                    Normalize(menu.Choices[index]),
                    normalizedChoice,
                    StringComparison.Ordinal))
            {
                return index;
            }
        }

        return null;
    }

    private static string Normalize(string value)
    {
        var words = new string(value
                .ToLowerInvariant()
                .Select(character =>
                    char.IsLetterOrDigit(character)
                    || char.IsWhiteSpace(character)
                        ? character
                        : ' ')
                .ToArray())
            .Split(
                new[] { ' ', '\t', '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words).Replace("push back", "pushback");
    }
}
