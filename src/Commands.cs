using Meitou.Simulation;

namespace RentAndRuin;

/// <summary>Commands from the window thread (ledger buttons, keys, F10 rows, the console) to the simulation, applied in RentSystem.Inputs at their tick.</summary>
internal abstract record RentCommand : SimCommand;

/// <summary>Lease the building (a TownBuilding key) with <paramref name="Tenant"/> (CharacterId text; empty = the first selected character).</summary>
internal sealed record RentHouse(string Building, string Tenant) : RentCommand;

internal sealed record PayLease(string Lease, long Amount) : RentCommand;

internal sealed record ExtendLease(string Lease) : RentCommand;

internal sealed record MoveOutLease(string Lease) : RentCommand;

internal sealed record PayDebt(string Debt, long Amount) : RentCommand;

internal sealed record TakeLoan(long Amount) : RentCommand;

internal sealed record BuyBack(string Lot) : RentCommand;

/// <summary>Book the selected inn's beds for a week, one per member of the selected character's squad.</summary>
internal sealed record BookLodging(string Building) : RentCommand;

/// <summary>Debug: what the console's test verbs ask (due now, a debt, collectors now, advance a lease's timer).</summary>
internal sealed record DebugRent(string Verb, string Argument) : RentCommand;
