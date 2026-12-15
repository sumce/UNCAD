using System.Collections.Generic;

namespace UNCAD.Tests
{
    // Typed view of tests/Fixtures/Golden/golden-library.json (Issue #33).
    // JavaScriptSerializer binds these public fields; keep names in sync with the JSON.
    public sealed class GoldenLibraryDto
    {
        public int SchemaVersion;
        public string Description;
        public string Workbook;
        public GoldenWorkbookExpectationDto WorkbookExpectation;
        public List<GoldenScenarioDto> Scenarios;
    }

    public sealed class GoldenWorkbookExpectationDto
    {
        public int ParsedRowCount;
        public List<string> ExcludedStrikethroughCircuits;
        public Dictionary<string, int> MachineRowCounts;
        public List<GoldenWorkbookRowDto> Rows;
    }

    public sealed class GoldenWorkbookRowDto
    {
        public string MachineId;
        public string CircuitName;
        public string UpstreamNumber;
    }

    public sealed class GoldenScenarioDto
    {
        public string Id;
        public string Title;
        public List<string> MachineIds;
        public bool WriteOutputs;
        public GoldenConfigDto Config;
        public List<GoldenCircuitDto> Circuits;
        public List<GoldenFrameDto> Frames;
        public Dictionary<string, GoldenStatusExpectationDto> Status;
        public List<string> ExpectedOutputs;
        public GoldenLegacyFrameDto LegacyFrame;
        public GoldenRecordUpdateDto RecordUpdate;
        public GoldenTableDiffDto TableDiff;
    }

    public sealed class GoldenConfigDto
    {
        public double OwnerReserveMillimeters;
        public double FlexibleConduitMeters;
    }

    public sealed class GoldenCircuitDto
    {
        public string MachineId;
        public string CircuitName;
        public string UpstreamNumber;
        public GoldenFactsDto Facts;
        public GoldenCircuitExpectationDto Expected;
    }

    public sealed class GoldenFactsDto
    {
        public double MeasuredCableMeters;
        public double DeviceReserveMillimeters;
        public List<GoldenBridgeFactDto> Bridges;
        public List<GoldenConduitFactDto> Conduits;
    }

    public sealed class GoldenBridgeFactDto
    {
        public string Spec;
        public double TotalMeters;
    }

    public sealed class GoldenConduitFactDto
    {
        public string Spec;
        public double TotalMeters;
    }

    public sealed class GoldenCircuitExpectationDto
    {
        public string DeviceLabel;
        public GoldenCableExpectationDto Cable;
        public bool DeviceReserveReminder;
        public GoldenDrawingInfoExpectationDto DrawingInfo;
        public List<GoldenBoqExpectationDto> Boq;
        public GoldenDataExpectationDto Data;
    }

    public sealed class GoldenCableExpectationDto
    {
        public double MeasuredMeters;
        public double PanelReserveMillimeters;
        public string PanelReserveLabel;
        public double DeviceReserveMillimeters;
        public double OwnerReserveMillimeters;
        public string TotalMeters;
    }

    public sealed class GoldenDrawingInfoExpectationDto
    {
        public string Floor;
        public string Date;
    }

    public sealed class GoldenBoqExpectationDto
    {
        public string Category;
        public string Code;
        public string Name;
        public string Unit;
        public string Quantity;
        public string DescriptionContains;
    }

    public sealed class GoldenDataExpectationDto
    {
        public string Cable;
        public string CableMeters;
        public string Diameter;
        public string FlexibleMeters;
        public int MaterialCount;
        public string UpstreamAxis;
        public string DownstreamAxis;
        public string UpstreamId;
        public string ReferenceCableMeters;
    }

    public sealed class GoldenFrameDto
    {
        public string Handle;
        public string MachineId;
        public string CircuitName;
        public string UpstreamNumber;
        // Simulates a copied frame whose persisted identity key points at an old upstream.
        public string KeyUpstream;
        // Simulates an old frame without a usable upstream identity key.
        public bool NoKey;
    }

    public sealed class GoldenStatusExpectationDto
    {
        public bool Complete;
        public int PairsByKey;
        public int PairsByName;
        public int MissingCount;
        public int UnresolvedCount;
        public int Provisional;
        public int DuplicateCount;
        public int ExtraCount;
        public List<string> CertainMissing;
    }

    public sealed class GoldenLegacyFrameDto
    {
        public string V1Json;
        public GoldenLegacyExpectationDto Expected;
    }

    public sealed class GoldenLegacyExpectationDto
    {
        public string SchemaVersion;
        public string MachineId;
        public string DeviceName;
        public string Fr;
        public string Region;
        public string OriginalCableModel;
        public string BoqCableModel;
        public string MeasuredCableM;
        public string PanelReserveMm;
        public string DeviceReserveMm;
        public string TotalCableM;
        public string HoseDiameter;
    }

    public sealed class GoldenRecordUpdateDto
    {
        public string Command;
        public string UtcNow;
        public string User;
        public GoldenPreviousRecordDto Previous;
        public GoldenUpdatedRecordExpectationDto Expected;
        public List<GoldenChangeExpectationDto> ExpectedChanges;
    }

    public sealed class GoldenPreviousRecordDto
    {
        public string MachineId;
        public string DeviceName;
        public string Region;
        public string OriginalCableModel;
        public string BoqCableModel;
        public string Fr;
        public string Detail;
        public string Seq;
        public string HoseDiameter;
        public string Next;
        public string UpstreamAxis;
        public string DownstreamAxis;
        public string DeviceFloor;
        public string PanelFloor;
        public string FacilitySwitch;
        public string LastModifiedUtc;
        public string LastModifiedUser;
        public string FilledUtc;
        public string LastCommand;
        public string FrameHandle;
        public string MeasuredCableM;
        public string PanelReserveMm;
        public string DeviceReserveMm;
        public string TotalCableM;
        public List<GoldenPreviousSubstitutionDto> Substitutions;
    }

    public sealed class GoldenPreviousSubstitutionDto
    {
        public string Category;
        public string Source;
        public string Code;
    }

    public sealed class GoldenUpdatedRecordExpectationDto
    {
        public string SchemaVersion;
        public string MachineId;
        public string DeviceName;
        public string Fr;
        public string FilledUtc;
        public string LastCommand;
        public string LastModifiedUtc;
        public string LastModifiedUser;
        public string MeasuredCableM;
        public string PanelReserveMm;
        public string DeviceReserveMm;
        public string TotalCableM;
        public int SubstitutionCount;
        public string SubstitutionCode;
    }

    public sealed class GoldenChangeExpectationDto
    {
        public string Field;
        public string Before;
        public string After;
        public string Command;
    }

    public sealed class GoldenTableDiffDto
    {
        public List<GoldenExistingRowDto> Existing;
        public List<GoldenDiffExpectationDto> Expected;
    }

    public sealed class GoldenExistingRowDto
    {
        public string Name;
        public string Unit;
        public string Quantity;
        public string Code;
    }

    public sealed class GoldenDiffExpectationDto
    {
        public string Status;
        public string Code;
        public string OldQuantity;
        public string NewQuantity;
    }
}
