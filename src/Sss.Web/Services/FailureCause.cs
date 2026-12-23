namespace Sss.Web.Services;

/// <summary>The causes of connection failures (ConnectionFailureEnumValue of the Citrix Monitor) in words. The page has the same texts in all languages (cause_N); these are for messages the server writes.</summary>
public static class FailureCause
{
    /// <summary>Failures that are intended: nobody has to act on them.</summary>
    public const int Maintenance = 9;

    private static readonly Dictionary<int, (string En, string De)> Texts = new()
    {
        [0] = ("Unknown cause", "Ursache unbekannt"),
        [1] = ("Unknown cause", "Ursache unbekannt"),
        [2] = ("Session could not be prepared", "Sitzung konnte nicht vorbereitet werden"),
        [3] = ("Machine did not register in time", "Maschine hat sich nicht rechtzeitig registriert"),
        [4] = ("Device did not reach the machine in time", "Gerät hat die Maschine nicht rechtzeitig erreicht"),
        [5] = ("No license or license server not reachable", "Keine Lizenz oder Lizenzserver nicht erreichbar"),
        [6] = ("Sign-in ticket not valid", "Anmeldeticket ungültig"),
        [7] = ("Connection broke off while it was set up", "Verbindung beim Aufbau abgebrochen"),
        [8] = ("General failure", "Allgemeiner Fehler"),
        [9] = ("Maintenance mode", "Wartungsmodus"),
        [10] = ("Application is disabled", "Anwendung ist deaktiviert"),
        [11] = ("Feature is not licensed", "Funktion ist nicht lizenziert"),
        [12] = ("No machine available", "Keine Maschine verfügbar"),
        [13] = ("Machine already in use", "Maschine ist schon belegt"),
        [14] = ("Protocol not allowed", "Protokoll nicht erlaubt"),
        [15] = ("Resource not available", "Ressource nicht verfügbar"),
        [16] = ("Taking over the active session is switched off", "Übernahme der aktiven Sitzung ist abgeschaltet"),
        [17] = ("Session to reconnect to not found", "Sitzung zum Wiederverbinden nicht gefunden"),
        [18] = ("Machine did not start", "Maschine ist nicht gestartet"),
        [19] = ("Session refused", "Sitzung abgelehnt"),
        [20] = ("Settings could not be applied", "Einstellungen konnten nicht gesetzt werden"),
        [21] = ("Limit of the application reached", "Grenze der Anwendung erreicht"),
        [22] = ("Limit of the application per user reached", "Grenze der Anwendung je Benutzer erreicht"),
        [23] = ("Machine could not be contacted", "Maschine war nicht erreichbar"),
        [24] = ("Limit of the application per machine reached", "Grenze der Anwendung je Maschine erreicht"),
        [25] = ("Limit of desktops reached", "Grenze der Desktops erreicht"),
        [26] = ("Cancelled by the user", "Vom Benutzer abgebrochen"),
        [27] = ("Network fault at the gateway", "Netzwerkfehler am Gateway"),
        [28] = ("Network fault at the machine", "Netzwerkfehler an der Maschine"),
        [29] = ("HDX handshake failed", "HDX-Handshake fehlgeschlagen"),
        [30] = ("Start was cancelled", "Start wurde abgebrochen"),
        [100] = ("No machine available", "Keine Maschine verfügbar"),
        [101] = ("Machine is not working", "Maschine funktioniert nicht"),
    };

    public static IEnumerable<int> Codes => Texts.Keys;
    public static bool Known(int code) => Texts.ContainsKey(code);

    /// <summary>"Code 12" in words; any other name stays as it is.</summary>
    public static string Text(string name, bool german) =>
        name.StartsWith("Code ", StringComparison.Ordinal) && int.TryParse(name.AsSpan(5), out var c) && Texts.TryGetValue(c, out var t) ? german ? t.De : t.En : name;
}
