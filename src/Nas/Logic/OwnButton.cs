namespace Nas;

/// <summary>
/// The person's own button in this app: its leases are made in the name of the app "nas", whose row in <c>rules</c> (migration 011) only gives them their length. That row is no rule a person or an app sees or changes, and the door of the other apps
/// never uses it, also for a connected app that calls itself "nas".
/// </summary>
public static class OwnButton
{
    public const string App = "nas";
}
