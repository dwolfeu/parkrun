using System;
using System.Collections.Generic;

namespace ParkrunScraper.Models;

/// <summary>One finisher row on an event results page.</summary>
public sealed record EventFinisher
{
    /// <summary>parkrun files every finisher without a scanned barcode under this one shared ID.</summary>
    public const string UnknownRunnerId = "2214";

    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string AgeGroup { get; init; } = "";
    public string Club { get; init; } = "";
    public int Position { get; init; }
    public TimeSpan? Time { get; init; }
    /// <summary>'M', 'F', or '\0' when parkrun shows none.</summary>
    public char Gender { get; init; }
    public int? GenderPosition { get; init; }
    public int? GenderTotal { get; init; }

    /// <summary>Lifetime totals as of the day the page was downloaded — not as of the event date.</summary>
    public int Runs { get; init; }
    public int Vols { get; init; }

    /// <summary>Achievement label in the event's own language (e.g. "New PB!", "Erstteilnahme!").</summary>
    public string Achievement { get; init; } = "";

    /// <summary>Language-independent markers, taken from the CSS class of the time cell.</summary>
    public bool IsPb { get; init; }
    public bool IsFirstTimer { get; init; }

    public bool IsUnknown => Id.Length == 0 || Id == UnknownRunnerId;
}

/// <summary>One volunteer row on an event results page.</summary>
public sealed record EventVolunteer
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Club { get; init; } = "";
    public IReadOnlyList<string> Roles { get; init; } = Array.Empty<string>();
    public int Credits { get; init; }
}
