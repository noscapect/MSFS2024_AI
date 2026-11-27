using Microsoft.VisualStudio.TestTools.UnitTesting;
using Msfs2024Ai.Copilot.Gsx;

namespace Msfs2024Ai.Copilot.Tests;

[TestClass]
public sealed class GsxPromptPolicyTests
{
    [TestMethod]
    public void FullFlightUsesTheGsxDeicingRecommendationAndRecognizesTheEngineStartHold()
    {
        const string title = "Ice warning: do you request the de-icing treatment?";
        Assert.AreEqual(1, GsxPromptPolicy.FindFullFlightDeicingReply(
            new GsxMenuSnapshot(title, new[] { "Yes", "No [GSX choice]" })));
        Assert.AreEqual(0, GsxPromptPolicy.FindFullFlightDeicingReply(
            new GsxMenuSnapshot(title, new[] { "Yes [GSX default choice]", "No" })));
        Assert.IsNull(GsxPromptPolicy.FindFullFlightDeicingReply(
            new GsxMenuSnapshot("Cancel pushback?", new[] { "Yes", "No [GSX choice]" })));
        Assert.IsTrue(GsxPromptPolicy.DefersEngineStartUntilPushbackEnds(
            "[GSX] Due to icing conditions, stand-by for engine start until Pushback completed and brakes set"));
    }

    [TestMethod]
    public void FullFlightChoosesAStandRouteAndCanStopAStraightPushWithoutAborting()
    {
        var directions = new GsxMenuSnapshot("Please select pushback direction",
            new[] { "QuickEdit Pushback", "Straight Pushback (manual stop)", "Nose right", "Nose left [GSX choice]" });
        Assert.AreEqual(3, GsxPromptPolicy.FindFullFlightPushbackRoute(directions));
        Assert.AreEqual(2, GsxPromptPolicy.FindFullFlightPushbackRoute(
            new GsxMenuSnapshot(directions.Title, directions.Choices.Take(3).ToArray())));
        Assert.AreEqual(1, GsxPromptPolicy.FindFullFlightPushbackRoute(
            new GsxMenuSnapshot(directions.Title, directions.Choices.Take(2).ToArray())));
        Assert.AreEqual(1, GsxPromptPolicy.FindFullFlightStopPushback(new GsxMenuSnapshot("Interrupt pushback?",
            new[] { "Abort pushback", "Stop here and complete pushback procedure", "Continue pushback" })));
        Assert.AreEqual(2, GsxPromptPolicy.FindPushbackDirectionAction(new GsxMenuSnapshot("Interrupt pushback?",
            new[] { "Yes", "No", "Select pushback direction", "Cameras" })));
        Assert.IsNull(GsxPromptPolicy.FindPushbackDirectionAction(directions));
        Assert.IsTrue(GsxPromptPolicy.RequestsParkingBrakeRelease("[GSX] Please release your parking brakes."));
        Assert.IsTrue(GsxPromptPolicy.RequestsParkingBrakeSet("[GSX] Set the parking brake."));
        Assert.IsTrue(GsxPromptPolicy.ConfirmsGroundCrewClear("[GSX] Left is clear, right is clear"));
        Assert.IsFalse(GsxPromptPolicy.ConfirmsGroundCrewClear("[GSX] Unlocking gear"));
        Assert.IsTrue(GsxPromptPolicy.IsWaitingForEngineStart(new GsxMenuSnapshot("Interrupt pushback?",
            new[] { "Engines not started, call you back later", "Abort pushback" })));
    }

    [TestMethod]
    public void FullFlightUsesGsxOperatorRecommendationAndBoardsBothGroups()
    {
        var operators = new GsxMenuSnapshot("Select handling operator",
            new[] { "Back", "Aviapartner", "Belgium Airport Services [GSX choice]" });
        Assert.AreEqual(2, GsxPromptPolicy.FindFullFlightBoardingReply(operators));
        Assert.AreEqual(1, GsxPromptPolicy.FindFullFlightBoardingReply(
            new GsxMenuSnapshot(operators.Title, operators.Choices.Take(2).ToArray())));
        Assert.AreEqual(3, GsxPromptPolicy.FindFullFlightBoardingReply(
            new GsxMenuSnapshot("Do you want to board crew?", new[] { "Nobody", "Crew", "Pilots", "Both" })));
    }

    [TestMethod]
    public void FullFlightDeclinesEarlyTugAndLeavesUnknownMenusUnanswered()
    {
        Assert.AreEqual(1, GsxPromptPolicy.FindFullFlightBoardingReply(
            new GsxMenuSnapshot("Attach Pushback Tug now?", new[] { "Yes", "No [GSX choice]" })));
        Assert.IsNull(GsxPromptPolicy.FindFullFlightBoardingReply(
            new GsxMenuSnapshot("Start pushback now?", new[] { "Yes", "No [GSX choice]" })));
        Assert.IsNull(GsxPromptPolicy.FindFullFlightBoardingReply(
            new GsxMenuSnapshot("Select handling operator", new[] { "Back", "Cancel" })));
    }

    [TestMethod]
    public void CachedGoodEngineMenuCannotBeAnsweredAfterStatusAdvances()
    {
        var menu = new GsxMenuSnapshot(
            "Interrupt pushback?",
            new[]
            {
                "Confirm good engine Start",
                "Stop here and complete pushback procedure"
            });

        Assert.IsFalse(GsxPromptPolicy.CanAnswerGoodEngineStart(
            true,
            new[] { "[GSX] Have a good trip" },
            menu));
    }

    [TestMethod]
    public void LiveGoodEngineMenuCanBeAnsweredWhilePromptIsCurrent()
    {
        var menu = new GsxMenuSnapshot(
            "Interrupt pushback?",
            new[] { "Confirm good engine Start", "Abort pushback" });

        Assert.IsTrue(GsxPromptPolicy.CanAnswerGoodEngineStart(
            true,
            new[]
            {
                "[GSX] Waiting your confirmation for good engine start (Confirm from the GSX Menu)"
            },
            menu));
    }

    [TestMethod]
    public void ClosedCachedMenuCannotAcceptRemoteChoice()
    {
        var menu = new GsxMenuSnapshot(
            "Select handling operator",
            new[] { "Operator A", "Operator B" });

        Assert.IsFalse(GsxPromptPolicy.CanSubmitRemoteChoice(false, menu, 0));
        Assert.IsTrue(GsxPromptPolicy.CanSubmitRemoteChoice(true, menu, 0));
        Assert.IsFalse(GsxPromptPolicy.CanSubmitRemoteChoice(true, menu, 2));
    }

    [DataTestMethod]
    [DataRow("[GSX] Waiting your confirmation for good engine start (Confirm from the GSX Menu)")]
    [DataRow("Confirm good engine Start")]
    public void GoodEngineStartStatusRequiresMenu(string status)
    {
        Assert.IsTrue(GsxPromptPolicy.RequiresGoodEngineStartMenu(new[] { status }));
    }

    [TestMethod]
    public void RoutinePushbackStatusDoesNotOpenMenu()
    {
        Assert.IsFalse(GsxPromptPolicy.RequiresGoodEngineStartMenu(
            new[] { "Pushback underway", "Release parking brakes" }));
    }

    [DataTestMethod]
    [DataRow("Confirm good engine start")]
    [DataRow("Engine start is good")]
    public void FindGoodEngineStartConfirmationSelectsPositiveResponse(string choiceText)
    {
        var menu = new GsxMenuSnapshot(
            "Confirm",
            new[] { "Cancel", choiceText });

        Assert.AreEqual(1, GsxPromptPolicy.FindGoodEngineStartConfirmation(menu));
    }

    [TestMethod]
    public void FindGoodEngineStartConfirmationDoesNotGuessUnrelatedChoices()
    {
        var menu = new GsxMenuSnapshot(
            "Services",
            new[] { "Request boarding", "Cancel pushback" });

        Assert.IsNull(GsxPromptPolicy.FindGoodEngineStartConfirmation(menu));
    }

    [TestMethod]
    public void RootServicesMenuIsInformational()
    {
        var menu = new GsxMenuSnapshot(
            "Activate Services at EBBR/Brussels National",
            new[]
            {
                "Request Deboarding",
                "Request Catering service",
                "Request Refueling",
                "Request Boarding",
                "Prepare for Push-back and Departure",
                "Operate Jetway",
                "Customize this Parking position"
            });

        Assert.IsTrue(GsxPromptPolicy.IsRootServicesMenu(menu));
    }

    [TestMethod]
    public void OperationalConfirmationIsNotRootServicesMenu()
    {
        var menu = new GsxMenuSnapshot(
            "Confirm good engine start",
            new[] { "Confirm good engine start", "Abort pushback" });

        Assert.IsFalse(GsxPromptPolicy.IsRootServicesMenu(menu));
    }

    [TestMethod]
    public void DetectsPushbackDirectionQuestion()
    {
        var menu = new GsxMenuSnapshot(
            "Select pushback direction",
            new[]
            {
                "Nose Right/Tail Left (LEFT)",
                "Nose Left/Tail Right (RIGHT)",
                "Straight pushback (manual stop, max 100 m)"
            });

        Assert.IsTrue(GsxPromptPolicy.IsPushbackDirectionMenu(menu));
    }

    [TestMethod]
    public void AttachPushbackTugPromptSelectsOnlyExplicitYes()
    {
        var menu = new GsxMenuSnapshot(
            "Attach Pushback Tug now?",
            new[] { "No", "Yes" });

        Assert.AreEqual(1, GsxPromptPolicy.FindAttachPushbackTugConfirmation(menu));
        Assert.IsNull(GsxPromptPolicy.FindAttachPushbackTugConfirmation(
            new GsxMenuSnapshot("Operate jetway now?", new[] { "No", "Yes" })));
    }

    [TestMethod]
    public void ContinuePushbackIsRecognizedOnlyFromRootServicesMenu()
    {
        var rootMenu = new GsxMenuSnapshot(
            "Activate Services at EBBR/Brussels National",
            new[]
            {
                "Deboarding no longer available",
                "Catering not available during departure",
                "Fuel Truck not available during departure",
                "Boarding no longer possible",
                "Continue Pushback",
                "Customize this Parking position"
            });

        Assert.AreEqual(4, GsxPromptPolicy.FindContinuePushbackAction(rootMenu));
        Assert.IsNull(GsxPromptPolicy.FindContinuePushbackAction(
            new GsxMenuSnapshot(
                "Interrupt pushback?",
                new[] { "Continue Pushback", "Abort pushback" })));
    }

    [TestMethod]
    public void MatchesRefreshedChoiceByPromptAndLabelInsteadOfOldIndex()
    {
        var refreshed = new GsxMenuSnapshot(
            "Select Push-back Direction",
            new[]
            {
                "QuickEdit Pushback",
                "Nose Left / Tail Right (RIGHT)",
                "Nose Right / Tail Left (LEFT)"
            });

        Assert.AreEqual(
            1,
            GsxPromptPolicy.FindMatchingChoice(
                refreshed,
                "Select pushback direction",
                "Nose Left/Tail Right (RIGHT)"));
    }

    [TestMethod]
    public void RefreshedChoiceRejectsChangedQuestion()
    {
        var changed = new GsxMenuSnapshot(
            "Confirm good engine start",
            new[] { "Confirm good engine start", "Abort pushback" });

        Assert.IsNull(GsxPromptPolicy.FindMatchingChoice(
            changed,
            "Select pushback direction",
            "Nose Left/Tail Right (RIGHT)"));
    }
}
