using static AleVista.Theme;

namespace AleVista;

/// <summary>
/// Profil anlegen/bearbeiten. Ohne andere PCs: Monitore an-/abhaken.
/// Mit verbundenen PCs (Maus &amp; Tastatur teilen): Liste aller Bildschirme, pro Bildschirm wählen, welcher PC ihn bekommt.
/// </summary>
internal sealed class ProfileEditorForm : DarkForm
{
    sealed class Item
    {
        public string? Id { get; init; }
        public string Label { get; init; } = "";
        public override string ToString() => Label;
    }

    readonly AppController _ctl;
    readonly Profile _profile;
    readonly TextBox _name;
    readonly List<(string id, CheckBox cb)> _checks = new();              // nur dieser PC
    readonly List<(ScreenGroup group, ScreenChoiceRow row)> _rows = new(); // mehrere PCs
    readonly List<SharePeer> _peers;
    readonly List<(string peerId, ComboBox cb)> _linkCombos = new();      // verknüpfte Profile
    readonly ComboBox _primary, _hotkey;
    readonly LayoutPreview _preview;
    readonly Label _note;
    readonly HashSet<string> _originalSet;
    bool _loading = true;

    bool MultiPc => _peers.Count > 0;

    public ProfileEditorForm(AppController ctl, Profile profile, bool isNew)
    {
        _ctl = ctl;
        _profile = profile;
        _originalSet = new HashSet<string>(profile.Monitors, StringComparer.OrdinalIgnoreCase);
        _peers = ctl.PeersWithDisplays();

        Text = isNew ? "Neues Profil" : "Profil bearbeiten";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;

        int left = S(24), colW = MultiPc ? S(470) : S(320);
        int rightX = left + colW + S(28), rightW = S(400);
        int y = S(20);

        Controls.Add(MakeLabel("NAME", Section, TextDim, new Point(left, y), colW));
        y += S(22);
        _name = MakeTextBox(profile.Name, new Point(left, y), colW);
        Controls.Add(_name);
        y += S(46);

        if (MultiPc) y = BuildScreenRows(left, y, colW, isNew);
        else y = BuildChecks(left, y, colW);

        y += S(14);
        Controls.Add(MakeLabel(MultiPc ? "HAUPTMONITOR AUF DIESEM PC" : "HAUPTMONITOR", Section, TextDim, new Point(left, y), colW));
        y += S(22);
        _primary = MakeCombo(new Point(left, y), Math.Min(colW, S(320)));
        _primary.SelectedIndexChanged += (_, _) => { if (!_loading) UpdatePreview(); };
        Controls.Add(_primary);
        y += S(44);

        Controls.Add(MakeLabel("TASTENKÜRZEL", Section, TextDim, new Point(left, y), colW));
        y += S(22);
        _hotkey = MakeCombo(new Point(left, y), Math.Min(colW, S(320)));
        _hotkey.Items.Add(new Item { Id = "0", Label = "Keins" });
        for (int i = 1; i <= 9; i++)
        {
            var owner = ctl.Data.Profiles.FirstOrDefault(p => p != profile && p.Hotkey == i);
            _hotkey.Items.Add(new Item { Id = i.ToString(), Label = $"Strg+Alt+{i}" + (owner != null ? $"  (von „{owner.Name}“ übernehmen)" : "") });
        }
        _hotkey.SelectedIndex = profile.Hotkey is >= 1 and <= 9 ? profile.Hotkey : 0;
        Controls.Add(_hotkey);
        y += S(48);

        if (ctl.Features.ProfileLinks) y = BuildLinks(left, y, colW);

        // rechte Spalte: Vorschau
        Controls.Add(MakeLabel("VORSCHAU", Section, TextDim, new Point(rightX, S(20)), rightW));
        _preview = new LayoutPreview { Location = new Point(rightX, S(42)), Size = new Size(rightW, S(230)), BackColor = Bg };
        Controls.Add(_preview);
        _note = MakeLabel("", Small, TextDim, new Point(rightX, S(284)), rightW, S(170));
        Controls.Add(_note);

        int bottom = Math.Max(y, S(470));
        ClientSize = new Size(rightX + rightW + S(24), bottom + S(56));

        var save = new Btn("Speichern", primary: true) { Width = S(120) };
        var cancel = new Btn("Abbrechen") { Width = S(110) };
        save.Location = new Point(ClientSize.Width - S(24) - save.Width, ClientSize.Height - S(20) - save.Height);
        cancel.Location = new Point(save.Left - S(10) - cancel.Width, save.Top);
        save.Click += (_, _) => SaveAndClose();
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.Add(save);
        Controls.Add(cancel);

        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } };

        RebuildPrimary(profile.Primary);
        _loading = false;
        UpdatePreview();
        Shown += (_, _) => { if (isNew) { _name.Focus(); _name.SelectAll(); } };
    }

    // ---------- Nur dieser PC: Häkchen ----------

    int BuildChecks(int left, int y, int colW)
    {
        Controls.Add(MakeLabel("MONITORE IN DIESEM PROFIL", Section, TextDim, new Point(left, y), colW));
        y += S(24);

        var ids = _ctl.OrderedMonitors();
        foreach (var id in _profile.Monitors)
            if (!ids.Contains(id, StringComparer.OrdinalIgnoreCase)) ids.Add(id);

        foreach (var id in ids)
        {
            bool usable = _ctl.InMaster(id) || _profile.Fixed != null && _originalSet.Contains(id);
            var tech = _ctl.TechOf(id);
            var label = $"{_ctl.NumberOf(id)}   {_ctl.NameOf(id)}" + (tech.Length > 0 ? $"  ({tech})" : "");
            if (!usable) label += "  – erst „Alle aktivieren & einlesen“";
            var cb = new CheckBox
            {
                Text = label,
                Checked = _originalSet.Contains(id),
                Enabled = usable,
                Location = new Point(left, y),
                Size = new Size(colW, S(28)),
                ForeColor = usable ? Theme.Text : TextDim,
                BackColor = Bg,
                FlatStyle = FlatStyle.Flat,
                Font = Body,
                Cursor = Cursors.Hand,
                AutoEllipsis = true,
                UseMnemonic = false,
            };
            cb.FlatAppearance.BorderColor = Border;
            cb.FlatAppearance.CheckedBackColor = AccentInk;
            cb.CheckedChanged += (_, _) => OnSelectionChanged();
            _checks.Add((id, cb));
            Controls.Add(cb);
            y += S(30);
        }
        if (ids.Count == 0)
        {
            Controls.Add(MakeLabel("Keine Monitore erkannt.", Body, TextDim, new Point(left, y), colW));
            y += S(30);
        }
        if (_ctl.Features.SharedProfiles && _ctl.Data.Share.Peers.Count > 0)
        {
            y += S(6);
            Controls.Add(MakeLabel(
                "Andere PCs erscheinen hier, sobald sie verbunden sind und dort „Gemeinsame Profile“ eingeschaltet ist (gleiche AleVista-Version).",
                Small, TextDim, new Point(left, y), colW, S(36)));
            y += S(38);
        }
        return y;
    }

    // ---------- Mehrere PCs: Bildschirme verteilen ----------

    string PcName(string pcId) => pcId.Length == 0 ? "Dieser PC" : _peers.FirstOrDefault(p => p.Id == pcId)?.Name ?? "anderer PC";

    int BuildScreenRows(int left, int y, int colW, bool isNew)
    {
        Controls.Add(MakeLabel("BILDSCHIRME VERTEILEN", Section, TextDim, new Point(left, y), colW));
        y += S(22);
        Controls.Add(MakeLabel("Wähle bei jedem Bildschirm, welcher PC ihn in diesem Profil bekommt – oder „Aus“.",
            Small, TextDim, new Point(left, y), colW, S(20)));
        y += S(26);

        foreach (var g in _ctl.ScreenGroups(_peers))
        {
            var options = new List<ScreenChoiceRow.Option>();
            foreach (var m in g.Members)
                options.Add(new ScreenChoiceRow.Option(PcName(m.PcId), m.PcId, m.Usable, m.PcId.Length == 0 ? Accent : Peer));
            options.Add(new ScreenChoiceRow.Option("Aus", null, true, Border));

            int selected = options.Count - 1;
            for (int i = 0; i < g.Members.Count; i++)
                if (IsOnInProfile(g.Members[i], isNew)) { selected = i; break; }

            var sub = new List<string>();
            if (g.Members.Count > 1) sub.Add($"hängt an {string.Join(" und ", g.Members.Select(m => PcName(m.PcId)))}");
            if (g.Members.Any(m => !m.Usable)) sub.Add("ausgegraut: dort erst „Alle aktivieren & einlesen“");

            var row = new ScreenChoiceRow(g.Name, string.Join("  ·  ", sub), options, selected, colW) { Location = new Point(left, y) };
            row.SelectionChanged += OnSelectionChanged;
            _rows.Add((g, row));
            Controls.Add(row);
            y += row.Height + S(6);
        }
        return y;
    }

    bool IsOnInProfile(ScreenMember m, bool isNew)
    {
        if (m.PcId.Length == 0) return !_profile.KeepLocal && _originalSet.Contains(m.MonitorId);
        var sel = _profile.Remote.FirstOrDefault(r => r.PeerId == m.PcId);
        if (sel != null) return sel.Monitors.Contains(m.MonitorId, StringComparer.OrdinalIgnoreCase);
        return isNew && m.Active; // neues Profil: aktueller Zustand des anderen PCs
    }

    List<string> LocalSelection() => MultiPc
        ? _rows.Where(r => r.row.Value == "").Select(r => r.group.Members.First(m => m.PcId.Length == 0).MonitorId).ToList()
        : _checks.Where(c => c.cb.Checked).Select(c => c.id).ToList();

    List<RemoteSelection> RemoteSelection()
    {
        // Auswahlen für PCs, deren Bildschirme gerade nicht bekannt sind, unverändert übernehmen
        var list = _profile.Remote.Where(r => _peers.All(p => p.Id != r.PeerId)).Select(r => r.Clone()).ToList();
        if (!MultiPc) return list;
        foreach (var peer in _peers)
        {
            var mons = _rows.Where(r => r.row.Value == peer.Id)
                .Select(r => r.group.Members.First(m => m.PcId == peer.Id).MonitorId).ToList();
            if (mons.Count == 0) continue; // PC ohne Bildschirm → bleibt unverändert
            list.Add(new RemoteSelection
            {
                PeerId = peer.Id,
                Monitors = mons,
                Primary = _profile.Remote.FirstOrDefault(r => r.PeerId == peer.Id)?.Primary,
            });
        }
        return list;
    }

    // ---------- Verknüpfte Profile ----------

    int BuildLinks(int left, int y, int colW)
    {
        Controls.Add(MakeLabel("VERKNÜPFTE PROFILE AUF ANDEREN PCS", Section, TextDim, new Point(left, y), colW));
        y += S(22);
        // PCs mit bekannter Profilliste und PCs, mit denen schon verknüpft ist (auch wenn sie gerade offline sind)
        var peers = _ctl.Data.Share.Peers
            .Where(p => p.Profiles is { Count: > 0 } || _profile.Links.Any(l => l.PeerId == p.Id))
            .ToList();
        if (peers.Count == 0)
        {
            Controls.Add(MakeLabel(
                "Noch kein anderer PC bekannt. Im Reiter „Andere PCs“ mit demselben Schlüssel verbinden – auf dem anderen PC muss „Profile verknüpfen“ ebenfalls eingeschaltet sein.",
                Small, TextDim, new Point(left, y), colW, S(36)));
            return y + S(44);
        }
        Controls.Add(MakeLabel("Wird dieses Profil hier aktiviert, schaltet der andere PC auf das gewählte Profil um.",
            Small, TextDim, new Point(left, y), colW, S(20)));
        y += S(26);

        int labelW = S(150);
        foreach (var peer in peers)
        {
            Controls.Add(MakeLabel(peer.Name.Length > 0 ? peer.Name : "anderer PC", Body, Theme.Text, new Point(left, y + S(3)), labelW - S(8)));
            var cb = MakeCombo(new Point(left + labelW, y), Math.Min(colW, S(320)) - labelW);
            cb.Items.Add(new Item { Id = null, Label = "Nicht verknüpft" });
            var link = _profile.Links.FirstOrDefault(l => l.PeerId == peer.Id);
            int sel = 0;
            foreach (var rp in peer.Profiles ?? new())
            {
                cb.Items.Add(new Item { Id = rp.Id, Label = rp.Name });
                if (link != null && link.ProfileId == rp.Id) sel = cb.Items.Count - 1;
            }
            if (link != null && sel == 0)
            {
                // Profil ist dort (noch) nicht bekannt – Verknüpfung trotzdem anzeigen und behalten
                cb.Items.Add(new Item { Id = link.ProfileId, Label = $"{link.ProfileName}  (gerade nicht gemeldet)" });
                sel = cb.Items.Count - 1;
            }
            cb.SelectedIndex = sel;
            cb.SelectedIndexChanged += (_, _) => { if (!_loading) UpdatePreview(); };
            _linkCombos.Add((peer.Id, cb));
            Controls.Add(cb);
            y += S(36);
        }
        return y + S(6);
    }

    List<ProfileLink> LinkSelection()
    {
        if (!_ctl.Features.ProfileLinks) return _profile.Links.Select(l => l.Clone()).ToList();
        var list = new List<ProfileLink>();
        foreach (var (peerId, cb) in _linkCombos)
        {
            if (cb.SelectedItem is not Item { Id: { } id }) continue;
            var name = _ctl.Peer(peerId)?.Profiles?.FirstOrDefault(p => p.Id == id)?.Name
                       ?? _profile.Links.FirstOrDefault(l => l.PeerId == peerId && l.ProfileId == id)?.ProfileName ?? "";
            list.Add(new ProfileLink { PeerId = peerId, ProfileId = id, ProfileName = name });
        }
        return list;
    }

    // ---------- gemeinsam ----------

    void OnSelectionChanged()
    {
        if (_loading) return;
        var keep = (_primary.SelectedItem as Item)?.Id;
        RebuildPrimary(keep);
        UpdatePreview();
    }

    void RebuildPrimary(string? select)
    {
        bool wasLoading = _loading;
        _loading = true;
        _primary.Items.Clear();
        _primary.Items.Add(new Item { Id = null, Label = "Automatisch" });
        int sel = 0;
        foreach (var id in LocalSelection())
        {
            _primary.Items.Add(new Item { Id = id, Label = $"{_ctl.NumberOf(id)}   {_ctl.NameOf(id)}" });
            if (select != null && string.Equals(select, id, StringComparison.OrdinalIgnoreCase)) sel = _primary.Items.Count - 1;
        }
        _primary.SelectedIndex = sel;
        _primary.Enabled = _primary.Items.Count > 1;
        _loading = wasLoading;
    }

    Profile Draft()
    {
        var local = LocalSelection();
        var set = new HashSet<string>(local, StringComparer.OrdinalIgnoreCase);
        var fixedStillValid = _profile.Fixed != null && set.SetEquals(_originalSet);
        bool keepLocal = MultiPc ? local.Count == 0 : false;
        return new Profile
        {
            Id = _profile.Id,
            Name = _name.Text.Trim(),
            Monitors = keepLocal ? new List<string>(_profile.Monitors) : local,
            Primary = (_primary.SelectedItem as Item)?.Id,
            Fixed = fixedStillValid ? _profile.Fixed : null,
            Hotkey = int.TryParse((_hotkey.SelectedItem as Item)?.Id, out var h) ? h : 0,
            KeepLocal = keepLocal,
            Remote = RemoteSelection(),
            Links = LinkSelection(),
        };
    }

    void UpdatePreview()
    {
        var d = Draft();
        _preview.Combined = _ctl.CombinedPreviewFor(d);
        var lines = new List<string>();
        if (MultiPc)
        {
            lines.Add("Grün = dieser PC, Blau = andere PCs. Beim Aktivieren werden alle PCs gleichzeitig umgeschaltet (sie müssen verbunden sein).");
            var idle = new List<string>();
            if (d.KeepLocal) idle.Add("dieser PC");
            idle.AddRange(_peers.Where(p => d.Remote.All(r => r.PeerId != p.Id)).Select(p => $"„{p.Name}“"));
            if (idle.Count > 0)
                lines.Add($"Ohne Bildschirm: {string.Join(", ", idle)} – wird nicht umgeschaltet (Windows braucht immer mindestens einen Bildschirm).");
            lines.Add("Hängt ein Bildschirm an beiden PCs, schaltet er auf den PC um, der ihm ein Bild liefert – dazu am Monitor die automatische Eingangswahl einschalten.");
        }
        else
        {
            if (_profile.Fixed != null)
                lines.Add(d.Fixed != null
                    ? "Dieses Profil nutzt die exakt gespeicherte Anordnung."
                    : "Monitorauswahl geändert: Die Anordnung wird jetzt aus der Vorlage (alle Monitore an) abgeleitet.");
            else
                lines.Add("Positionen stammen aus der Vorlage mit allen Monitoren. Lücken durch abgeschaltete Monitore werden automatisch geschlossen.");
            if (d.Monitors.Count == 0) lines.Add("Mindestens ein Monitor muss an sein.");
            lines.Add("Grüner Punkt = Hauptmonitor.");
        }
        if (d.Links.Count > 0)
            lines.Add("Verknüpft: " + string.Join(", ", d.Links.Select(l => $"„{_ctl.Peer(l.PeerId)?.Name ?? "anderer PC"}“ → {l.ProfileName}")) + ".");
        _note.Text = string.Join("\n\n", lines);
    }

    void SaveAndClose()
    {
        var d = Draft();
        if (d.Name.Length == 0) { MessageBox.Show(this, "Bitte gib dem Profil einen Namen.", "AleVista"); _name.Focus(); return; }
        if (MultiPc)
        {
            if (d.KeepLocal && d.Remote.Count == 0) { MessageBox.Show(this, "Bitte mindestens einen Bildschirm einem PC zuordnen.", "AleVista"); return; }
        }
        else if (d.Monitors.Count == 0) { MessageBox.Show(this, "Mindestens ein Monitor muss in dem Profil an sein.", "AleVista"); return; }

        _profile.Name = d.Name;
        _profile.Monitors = d.Monitors;
        _profile.Primary = d.Primary;
        _profile.Fixed = d.Fixed;
        _profile.Hotkey = d.Hotkey;
        _profile.KeepLocal = d.KeepLocal;
        _profile.Remote = d.Remote;
        _profile.Links = d.Links;
        if (d.Hotkey > 0)
            foreach (var other in _ctl.Data.Profiles)
                if (other != _profile && other.Hotkey == d.Hotkey) other.Hotkey = 0;

        DialogResult = DialogResult.OK;
        Close();
    }
}
