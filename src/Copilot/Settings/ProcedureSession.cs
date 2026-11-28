using Msfs2024Ai.Copilot.SimBrief;

namespace Msfs2024Ai.Copilot.Settings;

public sealed class ProcedureSession
{
    public string? ActiveProcedureId { get; set; }
    public int ActiveStepIndex { get; set; }
    public List<string> CompletedProcedureIds { get; set; } = new();
    public ImportedFlightPlan? ActiveFlightPlan { get; set; }
    public DepartureTaxiCheckpoint? DepartureTaxi { get; set; }
    public DateTime SavedUtc { get; set; }

    public void ResetProgress(DateTime savedUtc)
    {
        ActiveProcedureId = null;
        ActiveStepIndex = 0;
        CompletedProcedureIds.Clear();
        ActiveFlightPlan = null;
        DepartureTaxi = null;
        SavedUtc = savedUtc;
    }
}

public sealed class DepartureTaxiCheckpoint
{
    public DateTime PlanGeneratedUtc { get; set; }
    public string Airport { get; set; } = "";
    public string Runway { get; set; } = "";
    public string Taxiways { get; set; } = "";
    public double StartLatitude { get; set; }
    public double StartLongitude { get; set; }
    public double StartHeading { get; set; }
    public double? StartSurfaceType { get; set; }
}
