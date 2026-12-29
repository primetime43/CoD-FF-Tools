namespace FastFileLib;

/// <summary>PS3 entry point retained for callers that already selected this format.</summary>
public sealed class WaWPs3ZoneRebuilder(byte[] zone) : WaWZoneRebuilder(zone, Platform.PS3);
