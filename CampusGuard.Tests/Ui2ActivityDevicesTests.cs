using CampusGuard.Core.Application.Activity;
using CampusGuard.Core.Domain.Common;
using CampusGuard.Core.Domain.Entities;

namespace CampusGuard.Tests;

/// <summary>UI-2 step 1: the one classifier for device kinds and display names.</summary>
public class Ui2ActivityDevicesTests
{
    private static readonly List<CameraDevice> Cameras =
    [
        new() { Name = "Main Gate", Purpose = "Face", OperationalPurpose = CameraOperationalPurpose.Observation },
        new() { Name = "Gate 1 Terminal [Group: Gates | Bldg: Main]", Purpose = "Face", OperationalPurpose = CameraOperationalPurpose.FaceAccess },
        new() { Name = "Lane Reader", Purpose = "Both", OperationalPurpose = CameraOperationalPurpose.Anpr },
        new() { Name = "Plates Only", Purpose = "Plate", OperationalPurpose = CameraOperationalPurpose.Observation },
        new() { Name = "Corridor", Purpose = "Both", OperationalPurpose = CameraOperationalPurpose.RestrictedArea },
        new() { Name = "Rfid Cam", Purpose = "Face", OperationalPurpose = CameraOperationalPurpose.FaceAccess }
    ];

    [Theory]
    [InlineData("Main Gate", ActivityDeviceKind.Camera)]
    [InlineData("main gate", ActivityDeviceKind.Camera)]                       // names match without case
    [InlineData("Corridor", ActivityDeviceKind.Camera)]
    [InlineData("Gate 1 Terminal [Group: Gates | Bldg: Main]", ActivityDeviceKind.FaceTerminal)]
    [InlineData("Gate 1 Terminal", ActivityDeviceKind.AccessDevice)]            // the stored name is the key, not the display name
    [InlineData("Lane Reader", ActivityDeviceKind.Anpr)]
    [InlineData("Rfid_Gate_1", ActivityDeviceKind.CardReader)]
    [InlineData("gate-RFID-2", ActivityDeviceKind.CardReader)]
    [InlineData("Rfid Cam", ActivityDeviceKind.CardReader)]                     // "rfid" is checked first, as before UI-2
    [InlineData("Turnstile-7", ActivityDeviceKind.AccessDevice)]
    [InlineData("", ActivityDeviceKind.AccessDevice)]
    [InlineData(null, ActivityDeviceKind.AccessDevice)]
    public void Kind_IsOneOfTheFive(string? sourceId, ActivityDeviceKind expected)
    {
        Assert.Equal(expected, ActivityDevices.Kind(sourceId, Cameras));
    }

    [Fact]
    public void Kind_CoversEveryValueOfTheEnum()
    {
        var seen = new[] { "Main Gate", "Gate 1 Terminal [Group: Gates | Bldg: Main]", "Lane Reader", "Rfid_Gate_1", "Turnstile-7" }
            .Select(id => ActivityDevices.Kind(id, Cameras))
            .ToHashSet();

        Assert.Equal(Enum.GetValues<ActivityDeviceKind>().ToHashSet(), seen);
    }

    [Theory]
    [InlineData("Main Gate", "Main Gate")]
    [InlineData("  Main Gate  ", "Main Gate")]
    [InlineData("Gate 1 Terminal [Group: Gates | Bldg: Main]", "Gate 1 Terminal")]
    [InlineData("ANPR [Group: Hostels | Bldg: B]", "ANPR")]
    [InlineData("Gate[1]", "Gate[1]")]                // only " [" starts the metadata
    [InlineData(" [Group: Lab]", "[Group: Lab]")]     // nothing before the metadata: kept as it is
    [InlineData("", "Access Point")]
    [InlineData("   ", "Access Point")]
    [InlineData(null, "Access Point")]
    public void DisplayName_DropsTheBracketMetadata(string? sourceId, string expected)
    {
        Assert.Equal(expected, ActivityDevices.DisplayName(sourceId));
    }

    [Theory]
    [InlineData(ActivityDeviceKind.CardReader, "RFID Card")]
    [InlineData(ActivityDeviceKind.FaceTerminal, "Face Access")]
    [InlineData(ActivityDeviceKind.Camera, "Access Device")]
    [InlineData(ActivityDeviceKind.Anpr, "Access Device")]
    [InlineData(ActivityDeviceKind.AccessDevice, "Access Device")]
    public void AccessSourceLabel_KeepsTheEntryExitPagesThreeLabels(ActivityDeviceKind kind, string expected)
    {
        Assert.Equal(expected, ActivityDevices.AccessSourceLabel(kind));
    }

    [Theory]
    [InlineData("Main Gate", new[] { ActivityDeviceKind.Camera })]
    [InlineData("Gate 1 Terminal [Group: Gates | Bldg: Main]", new[] { ActivityDeviceKind.FaceTerminal })]
    [InlineData("Lane Reader", new[] { ActivityDeviceKind.Anpr })]
    [InlineData("Plates Only", new[] { ActivityDeviceKind.Anpr })]                                  // no face pipeline: not a camera chip
    [InlineData("Corridor", new[] { ActivityDeviceKind.Camera, ActivityDeviceKind.Anpr })]          // Both: faces and plates
    public void KindsOf_SaysWhatACameraCanProduce(string name, ActivityDeviceKind[] expected)
    {
        var camera = Cameras.Single(c => c.Name == name);

        Assert.Equal(expected.ToHashSet(), ActivityDevices.KindsOf(camera, Cameras).ToHashSet());
    }
}
