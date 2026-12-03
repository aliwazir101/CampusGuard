namespace CampusGuard.Core.Application.Vehicles;

/// <summary>
/// Canonical validation and status rules for the university vehicle
/// directory. Plate normalization deliberately reuses PlateWatchRules so
/// ANPR events, watchlist entries and registered vehicles share one key.
/// </summary>
public static class RegisteredVehicleRules
{
    public const string University = "University";
    public const string Staff = "Staff";
    public const string Student = "Student";
    public const string Contractor = "Contractor";
    public const string Visitor = "Visitor";

    public const string Active = "Active";
    public const string Suspended = "Suspended";
    public const string Inactive = "Inactive";
    public const string Expired = "Expired";

    public const string Normal = "Normal";
    public const string Vip = "VIP";
    public const string Blacklist = "Blacklist";

    public static readonly string[] OwnershipTypes =
    {
        University,
        Staff,
        Student,
        Contractor,
        Visitor
    };

    public static readonly string[] VehicleTypes =
    {
        "Car",
        "Motorcycle",
        "Van",
        "Bus",
        "Ambulance",
        "Truck",
        "Other"
    };

    public static readonly string[] StoredStatuses =
    {
        Active,
        Suspended,
        Inactive
    };

    public static readonly string[] SecurityCategories =
    {
        Normal,
        Vip,
        Blacklist
    };

    public static string NormalizePlate(string? plate) =>
        PlateWatchRules.Normalize(plate);

    public static string? CanonicalOwnershipType(string? value) =>
        Canonical(value, OwnershipTypes);

    public static string? CanonicalVehicleType(string? value) =>
        Canonical(value, VehicleTypes);

    public static string? CanonicalStoredStatus(string? value) =>
        Canonical(value, StoredStatuses);

    public static string? CanonicalSecurityCategory(string? value) =>
        Canonical(value, SecurityCategories);

    public static bool OwnerIsRequired(string? ownershipType)
    {
        string? canonical = CanonicalOwnershipType(ownershipType);
        return canonical is Staff or Student;
    }

    public static string EffectiveStatus(
        RegisteredVehicleSnapshot vehicle,
        DateTime utcNow)
    {
        string stored =
            CanonicalStoredStatus(vehicle.Status) ??
            Inactive;

        if (stored == Active &&
            vehicle.ValidUntilUtc.Date < utcNow.Date)
        {
            return Expired;
        }

        return stored;
    }

    public static string? Validate(
        string? plate,
        string? ownershipType,
        int? ownerPersonId,
        string? department,
        string? vehicleType,
        DateTime validFromUtc,
        DateTime validUntilUtc,
        string? status,
        string? securityCategory)
    {
        string key = NormalizePlate(plate);

        if (key.Length < 3)
            return "Plate number must contain at least 3 letters or digits.";

        if (key.Length > 20)
            return "Plate number is too long.";

        string? ownership =
            CanonicalOwnershipType(ownershipType);

        if (ownership == null)
        {
            return $"Ownership type must be one of: {string.Join(", ", OwnershipTypes)}.";
        }

        if (OwnerIsRequired(ownership) &&
            !ownerPersonId.HasValue)
        {
            return $"An existing People record is required for a {ownership} vehicle.";
        }

        if (ownership == University &&
            string.IsNullOrWhiteSpace(department))
        {
            return "Department is required for a university-owned vehicle.";
        }

        if (CanonicalVehicleType(vehicleType) == null)
        {
            return $"Vehicle type must be one of: {string.Join(", ", VehicleTypes)}.";
        }

        if (validUntilUtc.Date < validFromUtc.Date)
            return "Valid until cannot be earlier than valid from.";

        if (CanonicalStoredStatus(status) == null)
        {
            return $"Status must be one of: {string.Join(", ", StoredStatuses)}.";
        }

        if (CanonicalSecurityCategory(securityCategory) == null)
        {
            return $"Security category must be one of: {string.Join(", ", SecurityCategories)}.";
        }

        return null;
    }

    private static string? Canonical(
        string? value,
        IEnumerable<string> allowed)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        string candidate = value.Trim();

        return allowed.FirstOrDefault(item =>
            string.Equals(
                item,
                candidate,
                StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// Minimal immutable status input so Core rules do not depend on a
/// persistence entity instance.
/// </summary>
public readonly record struct RegisteredVehicleSnapshot(
    string Status,
    DateTime ValidUntilUtc);
