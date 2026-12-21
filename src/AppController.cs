namespace AleVista;

/// <param name="Group">0 = dieser PC, 1… = andere PCs (werden in der Vorschau anders eingefärbt).</param>
public sealed record PreviewItem(Rectangle Bounds, string Label, int Number, bool Enabled, bool Primary, int Group = 0);

/// <summary>Ein physischer Bildschirm und an welchen PCs er hängt.</summary>
public sealed class ScreenGroup
{
    public string Name { get; set; } = "";
    public List<ScreenMember> Members { get; set; } = new();
}

public sealed class ScreenMember
{
    /// <summary>"" = dieser PC, sonst ID des anderen PCs.</summary>
    public string PcId { get; set; } = "";
    public string MonitorId { get; set; } = "";
    public int Number { get; set; }
    /// <summary>In der Vorlage des PCs → kann eingeschaltet werden.</summary>
    public bool Usable { get; set; }
    public bool Active { get; set; }
}

/// <summary>Vorschau, ggf. aus mehreren PCs zusammengesetzt (Gruppenname je PC).</summary>
public sealed class CombinedPreview
{
    public List<PreviewItem> Items { get; } = new();
    public Dictionary<int, string> Groups { get; } = new();
}

/// <summary>Logik zwischen Windows-Anzeige-API, gespeicherten Daten und Oberfläche.</summary>
public sealed class AppController
{
    static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;

    public AppData Data { get; }
    public DisplaySnapshot? Master { get; private set; }
    public DisplaySnapshot? Current { get; private set; }
    public List<MonitorDesc> Connected { get; private set; } = new();
    public string? LastError { get; private set; }

    public event Action? Changed;
    /// <summary>Hinweis für die Statuszeile (z. B. Monitor nachträglich eingeschaltet oder an anderem Anschluss erkannt).</summary>
    public event Action<string>? Notice;

    System.Windows.Forms.Timer? _retryTimer;

    /// <summary>Ist ein anderer PC gerade verbunden? (wird vom Hauptfenster gesetzt)</summary>
    public Func<string, bool> IsPeerOnline { get; set; } = _ => false;

    public AppController(AppData data)
    {
        Data = data;
        try { Master = data.Master != null ? DisplaySnapshot.FromDto(data.Master) : null; }
        catch { Master = null; data.Master = null; }
        // Ältere Datei ohne Funktionsschalter: Funktionen, die schon benutzt werden, bleiben an.
        data.Settings.Features ??= new FeatureSettings
        {
            MouseKeyboard = data.Share.Enabled,
            SharedProfiles = data.Profiles.Any(p => p.KeepLocal || p.Remote.Count > 0),
        };
    }

    /// <summary>Ein-/ausschaltbare Funktionen (Einstellungen → „Funktionen …“).</summary>
    public FeatureSettings Features => Data.Settings.Features!;

    public void Save() => Store.Save(Data);
    public void NotifyChanged() { Save(); Changed?.Invoke(); }

    /// <summary>Liest den aktuellen Zustand aus Windows und lernt die Vorlage dazu.</summary>
    public void Refresh()
    {
        try
        {
            Current = DisplayManager.CaptureActive();
            Connected = DisplayManager.GetConnectedMonitors();
            LastError = null;
        }
        catch (Exception ex)
        {
            LastError = "Anzeigen konnten nicht ausgelesen werden: " + ex.Message;
        }

        foreach (var m in Connected)
        {
            var k = Data.Monitors.FirstOrDefault(x => Cmp.Equals(x.Id, m.Id));
            if (k == null) { k = new KnownMonitor { Id = m.Id }; Data.Monitors.Add(k); }
            if (!string.IsNullOrWhiteSpace(m.FriendlyName)) k.FriendlyName = m.FriendlyName;
            k.OutputTechnology = m.OutputTechnology;
            k.ConnectorInstance = m.ConnectorInstance;
            k.LastSeen = DateTime.Now;
        }
        MigrateMovedMonitors();

        // Vorlage lernen: wenn gerade mindestens alle Monitore der Vorlage an sind, ist das die neue Vorlage
        // (so werden auch Umsortierungen in den Windows-Anzeigeeinstellungen übernommen).
        if (Current != null && Current.Count > 0)
        {
            if (Master == null || Current.MonitorSet().IsSupersetOf(Master.MonitorSet()))
            {
                if (Master == null || Master.LayoutSignature() != Current.LayoutSignature())
                {
                    Master = Current.Clone();
                    Data.Master = Master.ToDto();
                }
            }
        }

        if (!Data.FirstRunDone && Master != null)
        {
            Data.FirstRunDone = true;
            if (Data.Profiles.Count == 0)
                Data.Profiles.Add(new Profile { Name = "Alle Monitore", Monitors = Master.MonitorIds.Distinct(Cmp).ToList() });
        }

        Save();
        Changed?.Invoke();
    }

    /// <summary>
    /// Windows vergibt einem Monitor eine neue ID, wenn er an einem anderen Anschluss steckt (z. B. zwei Kabel
    /// vertauscht). Dann zeigen Vorlage und Profile noch auf die alte, „nicht angeschlossene“ ID und der Monitor
    /// wird beim Umschalten übersprungen. Gleicher EDID-Schlüssel (Modell + Seriennummer) = gleicher Monitor →
    /// alte ID überall durch die neue ersetzen. Nur bei eindeutigen Schlüsseln.
    /// </summary>
    void MigrateMovedMonitors()
    {
        if (Connected.Count == 0) return;
        var connected = new HashSet<string>(Connected.Select(m => m.Id), Cmp);

        // Alle IDs, auf die etwas verweist, die gerade aber nicht angeschlossen sind
        var referenced = new HashSet<string>(Cmp);
        if (Master != null) referenced.UnionWith(Master.MonitorIds);
        foreach (var p in Data.Profiles)
        {
            referenced.UnionWith(p.Monitors);
            if (p.Fixed != null) referenced.UnionWith(p.Fixed.MonitorIds);
        }
        referenced.UnionWith(Data.Monitors.Select(m => m.Id));
        var stale = referenced.Where(id => !connected.Contains(id)).ToList();
        if (stale.Count == 0) return;

        string? Key(string id) => Edid.PhysicalKey(id);
        var connectedByKey = Connected.Select(m => (m.Id, Key: Key(m.Id))).Where(x => x.Key != null)
            .GroupBy(x => x.Key!, Cmp).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First().Id, Cmp);
        var staleByKey = stale.Select(id => (Id: id, Key: Key(id))).Where(x => x.Key != null)
            .GroupBy(x => x.Key!, Cmp).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First().Id, Cmp);

        var moved = new List<(string oldId, string newId)>();
        foreach (var (key, oldId) in staleByKey)
            if (connectedByKey.TryGetValue(key, out var newId)) moved.Add((oldId, newId));

        // Ausweichlösung, falls die EDID des alten Eintrags nicht (mehr) lesbar ist: gleicher Monitorname.
        // Nur für angeschlossene Monitore, die die Vorlage noch nicht kennt (= neu aufgetaucht), und nur bei
        // eindeutigen Namen auf beiden Seiten – zwei gleiche Monitore werden so nie vermischt.
        string Model(string id) => Known(id)?.FriendlyName?.Trim() ?? "";
        var usedOld = new HashSet<string>(moved.Select(m => m.oldId), Cmp);
        var usedNew = new HashSet<string>(moved.Select(m => m.newId), Cmp);
        var newIds = Connected.Select(m => m.Id).Where(id => !usedNew.Contains(id) && !InMaster(id) && Model(id).Length > 0).ToList();
        var oldIds = stale.Where(id => !usedOld.Contains(id) && Model(id).Length > 0
                                       && (InMaster(id) || Data.Profiles.Any(p => p.Monitors.Contains(id, Cmp)))).ToList();
        foreach (var n in newIds)
        {
            var name = Model(n);
            var olds = oldIds.Where(o => Model(o).Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            bool newUnique = Connected.Count(m => Model(m.Id).Equals(name, StringComparison.OrdinalIgnoreCase)) == 1;
            if (olds.Count == 1 && newUnique) moved.Add((olds[0], n));
        }
        if (moved.Count == 0) return;

        foreach (var (o, n) in moved) RenameMonitor(o, n);
        if (Master != null) Data.Master = Master.ToDto();
        Notice?.Invoke(moved.Count == 1
            ? $"{NameOf(moved[0].newId)} steckt an einem anderen Anschluss – Profile wurden automatisch angepasst."
            : $"{moved.Count} Monitore stecken an anderen Anschlüssen – Profile wurden automatisch angepasst.");
    }

    /// <summary>Von Hand: alter (nicht angeschlossener) Eintrag ist derselbe Monitor wie ein angeschlossener.</summary>
    public void MergeMonitor(string oldId, string newId)
    {
        if (Cmp.Equals(oldId, newId)) return;
        RenameMonitor(oldId, newId);
        if (Master != null) Data.Master = Master.ToDto();
        NotifyChanged();
    }

    /// <summary>Von Hand: nicht angeschlossenen Monitor vergessen (aus Vorlage, Profilen und Liste entfernen).</summary>
    public void ForgetMonitor(string id)
    {
        if (Master != null && Master.IndexOf(id) >= 0 && Master.Count > 1)
        {
            Master = Master.Filter(x => !Cmp.Equals(x, id));
            Data.Master = Master.ToDto();
        }
        foreach (var p in Data.Profiles)
        {
            p.Monitors = p.Monitors.Where(x => !Cmp.Equals(x, id)).ToList();
            if (Cmp.Equals(p.Primary, id)) p.Primary = null;
            if (p.Fixed != null && p.Fixed.MonitorIds.Contains(id, Cmp))
            {
                try
                {
                    var s = DisplaySnapshot.FromDto(p.Fixed).Filter(x => !Cmp.Equals(x, id));
                    p.Fixed = s.Count > 0 ? s.ToDto() : null;
                }
                catch { p.Fixed = null; }
            }
        }
        var k = Known(id);
        if (k != null) Data.Monitors.Remove(k);
        NotifyChanged();
    }

    /// <summary>Text für die Fehlersuche (Monitore mit IDs, EDID-Schlüssel, Vorlage).</summary>
    public string Diagnostics()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"AleVista {AppInfo.Version}  ·  {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"Vorlage: {(Master == null ? "keine" : Master.Count + " Monitore")}  ·  Profile: {Data.Profiles.Count}");
        var ids = OrderedMonitors();
        foreach (var k in Data.Monitors) if (!ids.Contains(k.Id, Cmp)) ids.Add(k.Id);
        foreach (var id in ids)
        {
            var k = Known(id);
            sb.AppendLine($"{NumberOf(id)}. {NameOf(id)} [{k?.FriendlyName}] {TechOf(id)}" +
                          $" | angeschlossen={IsConnected(id)} an={IsActive(id)} Vorlage={InMaster(id)}" +
                          $" | Profile={Data.Profiles.Count(p => p.Monitors.Contains(id, Cmp))}" +
                          $" | EDID={Edid.PhysicalKey(id) ?? "–"}");
            sb.AppendLine("   " + id);
        }
        foreach (var (o, n) in Data.MonitorRenames) sb.AppendLine($"umbenannt: {o} → {n}");
        return sb.ToString();
    }

    /// <summary>Alte Monitor-ID überall durch die neue ersetzen (Vorlage, Profile, Namen).</summary>
    void RenameMonitor(string o, string n)
    {
        static List<string> Swap(List<string> list, string o, string n) =>
            list.Select(x => Cmp.Equals(x, o) ? n : x).Distinct(Cmp).ToList();

        // Steckt der neue schon in einem Snapshot, fliegt der alte Pfad raus – sonst wird nur die ID getauscht.
        DisplaySnapshot Fix(DisplaySnapshot s)
        {
            if (s.IndexOf(o) < 0) return s;
            if (s.IndexOf(n) >= 0) return s.Filter(id => !Cmp.Equals(id, o));
            for (int i = 0; i < s.MonitorIds.Length; i++)
                if (Cmp.Equals(s.MonitorIds[i], o)) s.MonitorIds[i] = n;
            return s;
        }

        if (Master != null) Master = Fix(Master);
        foreach (var p in Data.Profiles)
        {
            p.Monitors = Swap(p.Monitors, o, n);
            if (Cmp.Equals(p.Primary, o)) p.Primary = n;
            if (p.Fixed != null && p.Fixed.MonitorIds.Contains(o, Cmp))
            {
                try { p.Fixed = Fix(DisplaySnapshot.FromDto(p.Fixed)).ToDto(); }
                catch { p.Fixed.MonitorIds = Swap(p.Fixed.MonitorIds, o, n); }
            }
        }
        var oldK = Known(o);
        var newK = Known(n);
        if (oldK != null)
        {
            if (newK != null && string.IsNullOrWhiteSpace(newK.Alias)) newK.Alias = oldK.Alias;
            Data.Monitors.Remove(oldK);
        }
        foreach (var k in Data.MonitorRenames.Where(kv => Cmp.Equals(kv.Value, o)).Select(kv => kv.Key).ToList())
            Data.MonitorRenames[k] = n;
        Data.MonitorRenames[o] = n;
    }

    /// <summary>Aktuelle Anordnung als Vorlage übernehmen (nach „Alle aktivieren“).</summary>
    public void SetMasterFromCurrent()
    {
        if (Current == null || Current.Count == 0) return;
        Master = Current.Clone();
        Data.Master = Master.ToDto();
        Save();
        Changed?.Invoke();
    }

    // ---------- Monitore ----------

    public KnownMonitor? Known(string id) => Data.Monitors.FirstOrDefault(m => Cmp.Equals(m.Id, id));

    public string NameOf(string id)
    {
        var k = Known(id);
        if (!string.IsNullOrWhiteSpace(k?.Alias)) return k!.Alias!;
        if (!string.IsNullOrWhiteSpace(k?.FriendlyName)) return k!.FriendlyName;
        return "Monitor";
    }

    public string TechOf(string id)
    {
        var k = Known(id);
        if (k == null) return "";
        var tech = DisplayManager.TechName(k.OutputTechnology);
        var sameTech = Data.Monitors.Count(m => m.OutputTechnology == k.OutputTechnology) > 1;
        return sameTech ? $"{tech} {k.ConnectorInstance + 1}" : tech;
    }

    public bool IsConnected(string id) => Connected.Any(m => Cmp.Equals(m.Id, id));
    public bool IsActive(string id) => Current?.IndexOf(id) >= 0;

    /// <summary>Monitore in fester Reihenfolge (Vorlage von links nach rechts, dann übrige angeschlossene).</summary>
    public List<string> OrderedMonitors()
    {
        var list = new List<string>();
        if (Master != null)
        {
            var order = Enumerable.Range(0, Master.Count)
                .Select(i => (id: Master.MonitorIds[i], r: Master.SourceRect(i) ?? Rectangle.Empty))
                .OrderBy(t => t.r.X).ThenBy(t => t.r.Y);
            foreach (var (id, _) in order)
                if (!list.Contains(id, Cmp)) list.Add(id);
        }
        if (Current != null)
            foreach (var id in Current.MonitorIds)
                if (!list.Contains(id, Cmp)) list.Add(id);
        foreach (var m in Connected)
            if (!list.Contains(m.Id, Cmp)) list.Add(m.Id);
        return list;
    }

    public bool InMaster(string id) => Master?.IndexOf(id) >= 0;

    public int NumberOf(string id)
    {
        var i = OrderedMonitors().FindIndex(x => Cmp.Equals(x, id));
        return i >= 0 ? i + 1 : 0;
    }

    // ---------- Profile ----------

    public DisplaySnapshot? BuildSnapshot(Profile p)
    {
        if (p.Fixed != null)
        {
            DisplaySnapshot s;
            try { s = DisplaySnapshot.FromDto(p.Fixed); } catch { return null; }
            if (!string.IsNullOrEmpty(p.Primary)) Layout.SetOrigin(s, p.Primary);
            return s;
        }
        if (Master == null) return null;
        var set = new HashSet<string>(p.Monitors, Cmp);
        var d = Master.Filter(set.Contains);
        if (d.Count == 0) return null;
        Layout.Normalize(d, p.Primary);
        return d;
    }

    public ApplyResult Apply(Profile p)
    {
        if (p.KeepLocal && !Features.SharedProfiles)
            return ApplyResult.Fail("Dieses Profil schaltet nur andere PCs um. „Gemeinsame Profile“ ist in den Einstellungen (⚙ → Funktionen) ausgeschaltet.");
        if (p.KeepLocal)
            return ApplyResult.Fail("Dieses Profil schaltet nur andere PCs um – das geht nur über das laufende AleVista (Fenster, Tray oder Tastenkürzel).");
        var s = BuildSnapshot(p);
        if (s == null)
            return ApplyResult.Fail("Für dieses Profil fehlt die Vorlage. Bitte einmal „Alle aktivieren & einlesen“ ausführen.");
        return DisplayManager.Apply(s);
    }

    /// <summary>
    /// Wie <see cref="Apply"/>, aber Monitore, die Windows gerade nicht meldet (z. B. DisplayPort-Monitor im Standby
    /// oder auf dem Eingang eines anderen PCs), werden bis zu 20 s beobachtet und nachträglich eingeschaltet.
    /// Nur vom UI-Thread aufrufen.
    /// </summary>
    public ApplyResult ApplyAndWatch(Profile p)
    {
        CancelRetry();
        var r = Apply(p);
        if (r.Ok && r.Missing.Count > 0) WatchMissing(p, r.Missing, DateTime.Now.AddSeconds(20));
        return r;
    }

    /// <summary>Nachträgliches Einschalten abbrechen (z. B. beim Zurücksetzen).</summary>
    public void CancelRetry()
    {
        _retryTimer?.Dispose();
        _retryTimer = null;
    }

    string Names(IEnumerable<string> ids) => string.Join(", ", ids.Select(id => $"{NameOf(id)} ({NumberOf(id)})"));

    void WatchMissing(Profile p, List<string> missing, DateTime until)
    {
        var t = new System.Windows.Forms.Timer { Interval = 1000 };
        _retryTimer = t;
        t.Tick += (_, _) =>
        {
            if (_retryTimer != t) { t.Dispose(); return; }
            List<MonitorDesc> conn;
            try { conn = DisplayManager.GetConnectedMonitors(); } catch { conn = new(); }
            var back = missing.Where(id => conn.Any(m => Cmp.Equals(m.Id, id))).ToList();
            if (back.Count == 0)
            {
                if (DateTime.Now < until) return;
                CancelRetry();
                Notice?.Invoke($"„{p.Name}“: Windows meldet {Names(missing)} nicht – Monitor eingeschaltet und am richtigen Eingang?");
                return;
            }
            CancelRetry();
            var r = Apply(p);
            if (!r.Ok)
            {
                Notice?.Invoke($"„{p.Name}“: {Names(back)} nachträglich einschalten fehlgeschlagen: {r.Message}");
                return;
            }
            Notice?.Invoke($"„{p.Name}“: {Names(back)} nachträglich eingeschaltet.");
            if (r.Missing.Count > 0 && DateTime.Now < until) WatchMissing(p, r.Missing, until);
        };
        t.Start();
    }

    public bool IsProfileActive(Profile p)
    {
        bool any = false;
        if (!p.KeepLocal)
        {
            if (Current == null || Current.Count == 0 || !Current.MonitorSet().SetEquals(p.Monitors)) return false;
            any = true;
        }
        if (!Features.SharedProfiles) return any;
        foreach (var r in p.Remote)
        {
            var peer = Peer(r.PeerId);
            if (peer?.Displays == null || !IsPeerOnline(r.PeerId)) return false;
            var active = new HashSet<string>(peer.Displays.Monitors.Where(m => m.Active).Select(m => m.Id), Cmp);
            if (!active.SetEquals(r.Monitors)) return false;
            any = true;
        }
        return any;
    }

    // ---------- Andere PCs (gemeinsame Profile) ----------

    public SharePeer? Peer(string id) => Data.Share.Peers.FirstOrDefault(p => p.Id == id);

    /// <summary>Andere PCs, deren Monitore bekannt sind (leer, wenn „Gemeinsame Profile“ ausgeschaltet ist).</summary>
    public List<SharePeer> PeersWithDisplays() => !Features.SharedProfiles ? new() :
        Data.Share.Peers.Where(p => p.Displays != null && p.Displays.Monitors.Count > 0).ToList();

    /// <summary>Andere PCs, deren Profile bekannt sind (für verknüpfte Profile).</summary>
    public List<SharePeer> PeersWithProfiles() => Data.Share.Peers.Where(p => p.Profiles != null && p.Profiles.Count > 0).ToList();

    /// <summary>Profile dieses PCs für andere PCs (verknüpfte Profile).</summary>
    public List<RemoteProfile> ExportProfiles() =>
        Data.Profiles.Select(p => new RemoteProfile { Id = p.Id, Name = p.Name }).ToList();

    /// <summary>Wirksame Verknüpfungen eines Profils (leer, wenn „Profile verknüpfen“ ausgeschaltet ist).</summary>
    public List<ProfileLink> LinksOf(Profile p) =>
        Features.ProfileLinks ? p.Links.Where(l => l.PeerId.Length > 0 && l.ProfileId.Length > 0).ToList() : new();

    /// <summary>Auftrag eines anderen PCs über ein verknüpftes Profil: hier dieses Profil aktivieren (ohne Weiterleitung).</summary>
    public ApplyResult ApplyLinked(string profileId, string profileName)
    {
        var p = Data.Profiles.FirstOrDefault(x => x.Id == profileId)
                ?? Data.Profiles.FirstOrDefault(x => x.Name.Equals(profileName, StringComparison.OrdinalIgnoreCase));
        if (p == null) return ApplyResult.Fail($"Das verknüpfte Profil „{profileName}“ gibt es dort nicht mehr.");
        if (p.KeepLocal) return ApplyResult.Fail($"„{p.Name}“ schaltet nur andere PCs um und kann nicht verknüpft ausgelöst werden.");
        return ApplyAndWatch(p);
    }

    /// <summary>Monitore dieses PCs für andere PCs beschreiben.</summary>
    public RemoteDisplays ExportDisplays()
    {
        var d = new RemoteDisplays { HasMaster = Master != null };
        var cur = CurrentLayout().ToDictionary(c => c.Id, c => c, Cmp);
        foreach (var id in OrderedMonitors())
        {
            var m = new RemoteMonitor
            {
                Id = id,
                Name = NameOf(id),
                Tech = TechOf(id),
                Number = NumberOf(id),
                Active = IsActive(id),
                Connected = IsConnected(id),
                PhysicalKey = Edid.PhysicalKey(id),
            };
            int mi = Master?.IndexOf(id) ?? -1;
            var mr = mi >= 0 ? Master!.SourceRect(mi) : null;
            if (mr != null)
            {
                m.InMaster = true;
                m.X = mr.Value.X; m.Y = mr.Value.Y; m.W = mr.Value.Width; m.H = mr.Value.Height;
            }
            if (cur.TryGetValue(id, out var c))
            {
                m.InCurrent = true;
                m.CX = c.Rect.X; m.CY = c.Rect.Y; m.CW = c.Rect.Width; m.CH = c.Rect.Height;
                m.CurrentPrimary = c.Primary;
            }
            d.Monitors.Add(m);
        }
        return d;
    }

    /// <summary>
    /// Alle Bildschirme über alle PCs. Ein Bildschirm, der an mehreren PCs hängt (gleiche EDID), erscheint nur einmal
    /// mit einem Eintrag je PC. PcId "" = dieser PC.
    /// </summary>
    public List<ScreenGroup> ScreenGroups(IEnumerable<SharePeer> peers)
    {
        var entries = new List<(string key, ScreenMember m, string name)>();
        foreach (var id in OrderedMonitors())
        {
            if (!InMaster(id) && !IsConnected(id)) continue;
            entries.Add((Edid.PhysicalKey(id) ?? "local:" + id,
                new ScreenMember { PcId = "", MonitorId = id, Number = NumberOf(id), Usable = InMaster(id), Active = IsActive(id) },
                NameOf(id)));
        }
        foreach (var peer in peers)
            foreach (var m in peer.Displays?.Monitors ?? new())
                entries.Add((string.IsNullOrEmpty(m.PhysicalKey) ? $"{peer.Id}:{m.Id}" : m.PhysicalKey!,
                    new ScreenMember { PcId = peer.Id, MonitorId = m.Id, Number = m.Number, Usable = m.InMaster, Active = m.Active },
                    m.Name));

        var groups = new List<ScreenGroup>();
        foreach (var g in entries.GroupBy(e => e.key))
        {
            var list = g.ToList();
            // Gleicher Schlüssel zweimal am selben PC (z. B. zwei gleiche Monitore ohne Seriennummer) → nicht zusammenfassen
            bool ambiguous = list.GroupBy(e => e.m.PcId).Any(x => x.Count() > 1);
            if (ambiguous)
                foreach (var e in list) groups.Add(new ScreenGroup { Name = e.name, Members = { e.m } });
            else
                groups.Add(new ScreenGroup { Name = list[0].name, Members = list.Select(e => e.m).ToList() });
        }
        return groups;
    }

    /// <summary>Auftrag eines anderen PCs: genau diese Monitore einschalten (aus der Vorlage abgeleitet).</summary>
    public ApplyResult ApplyMonitors(List<string> monitors, string? primary)
    {
        // Der andere PC kennt evtl. noch die alte ID eines umgesteckten Monitors
        var known = monitors.Select(id => Data.MonitorRenames.GetValueOrDefault(id) ?? id)
            .Where(InMaster).Distinct(Cmp).ToList();
        if (primary != null) primary = Data.MonitorRenames.GetValueOrDefault(primary) ?? primary;
        if (known.Count == 0) return ApplyResult.Fail("Keiner der gewünschten Monitore ist hier in der Vorlage. Bitte dort einmal „Alle aktivieren & einlesen“.");
        return ApplyAndWatch(new Profile { Name = "Gemeinsames Profil", Monitors = known, Primary = primary });
    }

    static List<PreviewItem> RemoteItems(RemoteDisplays d, HashSet<string>? on, int group)
    {
        var items = new List<PreviewItem>();
        foreach (var m in d.Monitors)
        {
            if (on == null)
            {
                if (m.InCurrent && m.CW > 0)
                    items.Add(new PreviewItem(m.CurrentRect, m.Name, m.Number, m.Active, m.CurrentPrimary, group));
            }
            else if (m.InMaster && m.W > 0)
                items.Add(new PreviewItem(m.MasterRect, m.Name, m.Number, on.Contains(m.Id), false, group));
        }
        return items;
    }

    /// <summary>Setzt die Gruppen nebeneinander (andere PCs je nach Anordnung links oder rechts von diesem PC).</summary>
    static void Append(CombinedPreview cp, List<PreviewItem> items, int group, string name, bool left)
    {
        if (items.Count == 0) return;
        cp.Groups[group] = name;
        if (cp.Items.Count == 0) { cp.Items.AddRange(items); return; }
        var u = Union(cp.Items);
        var r = Union(items);
        int gap = Math.Max(160, Math.Max(u.Height, r.Height) / 5);
        int dx = left ? u.Left - gap - r.Right : u.Right + gap - r.Left;
        int dy = u.Top - r.Top;
        foreach (var it in items)
        {
            var b = it.Bounds;
            b.Offset(dx, dy);
            cp.Items.Add(it with { Bounds = b });
        }
    }

    static Rectangle Union(List<PreviewItem> items)
    {
        var u = items[0].Bounds;
        foreach (var i in items) u = Rectangle.Union(u, i.Bounds);
        return u;
    }

    /// <summary>Vorschau eines (ggf. gemeinsamen) Profils über alle PCs.</summary>
    public CombinedPreview CombinedPreviewFor(Profile p)
    {
        var cp = new CombinedPreview();
        var local = PreviewFor(p);
        if (!Features.SharedProfiles) { cp.Items.AddRange(local); return cp; }
        if (p.KeepLocal) local = local.Select(i => i with { Enabled = false, Primary = false }).ToList();
        int g = 1;
        bool remote = false;
        var parts = new List<(List<PreviewItem>, int, string, bool)>();
        foreach (var r in p.Remote)
        {
            var peer = Peer(r.PeerId);
            if (peer?.Displays == null) continue;
            var items = RemoteItems(peer.Displays, new HashSet<string>(r.Monitors, Cmp), g);
            parts.Add((items, g, peer.Name, peer.X < 0));
            remote = true;
            g++;
        }
        Append(cp, local, 0, p.KeepLocal ? "Dieser PC (unverändert)" : "Dieser PC", false);
        foreach (var (items, grp, name, left) in parts) Append(cp, items, grp, name, left);
        if (!remote) cp.Groups.Clear();
        return cp;
    }

    /// <summary>Aktuelle Anordnung dieses PCs und aller verbundenen PCs.</summary>
    public CombinedPreview CombinedCurrent()
    {
        var cp = new CombinedPreview();
        Append(cp, PreviewCurrent(), 0, "Dieser PC", false);
        int g = 1;
        foreach (var peer in PeersWithDisplays())
        {
            if (!IsPeerOnline(peer.Id)) continue;
            Append(cp, RemoteItems(peer.Displays!, null, g), g, peer.Name, peer.X < 0);
            g++;
        }
        if (g == 1) cp.Groups.Clear();
        return cp;
    }

    public List<PreviewItem> PreviewFor(Profile p)
    {
        var items = new List<PreviewItem>();
        if (p.Fixed != null)
        {
            var s = BuildSnapshot(p);
            if (s == null) return items;
            var prim = s.PrimaryMonitorId();
            for (int i = 0; i < s.Count; i++)
            {
                var r = s.SourceRect(i);
                if (r == null) continue;
                var id = s.MonitorIds[i];
                items.Add(new PreviewItem(r.Value, NameOf(id), NumberOf(id), true, Cmp.Equals(id, prim)));
            }
            return items;
        }
        if (Master == null) return items;
        var built = BuildSnapshot(p);
        var primary = built?.PrimaryMonitorId();
        var set = new HashSet<string>(p.Monitors, Cmp);
        for (int i = 0; i < Master.Count; i++)
        {
            var r = Master.SourceRect(i);
            if (r == null) continue;
            var id = Master.MonitorIds[i];
            items.Add(new PreviewItem(r.Value, NameOf(id), NumberOf(id), set.Contains(id), Cmp.Equals(id, primary)));
        }
        return items;
    }

    public List<PreviewItem> PreviewCurrent() =>
        CurrentLayout().Select(c => new PreviewItem(c.Rect, NameOf(c.Id), NumberOf(c.Id), c.Enabled, c.Primary)).ToList();

    List<(string Id, Rectangle Rect, bool Enabled, bool Primary)> CurrentLayout()
    {
        var items = new List<(string, Rectangle, bool, bool)>();
        if (Current == null) return items;
        var prim = Current.PrimaryMonitorId();
        var useMaster = Master != null && Master.MonitorSet().IsSupersetOf(Current.MonitorSet());
        var src = useMaster ? Master! : Current;
        var active = Current.MonitorSet();
        for (int i = 0; i < src.Count; i++)
        {
            var r = src.SourceRect(i);
            if (r == null) continue;
            var id = src.MonitorIds[i];
            if (items.Any(x => Cmp.Equals(x.Item1, id))) continue;
            items.Add((id, r.Value, active.Contains(id), Cmp.Equals(id, prim)));
        }
        return items;
    }
}
