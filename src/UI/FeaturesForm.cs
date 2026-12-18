using static AleVista.Theme;

namespace AleVista;

/// <summary>Einstellungen → „Funktionen“: neuere Funktionen einzeln ein- und ausschalten.</summary>
internal sealed class FeaturesForm : DarkForm
{
    readonly Toggle _mouse, _shared, _links;

    public FeatureSettings Result => new()
    {
        MouseKeyboard = _mouse.Checked,
        SharedProfiles = _shared.Checked,
        ProfileLinks = _links.Checked,
    };

    public FeaturesForm(FeatureSettings current)
    {
        Text = "Funktionen";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;

        int left = S(24), w = S(480), y = S(18);
        Controls.Add(MakeLabel("Funktionen ein- und ausschalten", Bold, Theme.Text, new Point(left, y), w));
        y += S(30);
        var intro = MakeLabel(
            "Ausgeschaltete Funktionen verschwinden aus Fenster, Tray und Profil-Editor. Ihre Einstellungen bleiben gespeichert " +
            "und sind nach dem Einschalten wieder da. Die Monitorprofile auf diesem PC funktionieren immer.",
            Small, TextDim, new Point(left, y), w, S(50));
        Controls.Add(intro);
        y += S(58);

        Toggle Add(string title, string desc, bool on)
        {
            var t = new Toggle(title, desc) { Checked = on, Location = new Point(left, y), Width = w };
            Controls.Add(t);
            y += t.Height + S(10);
            return t;
        }

        _mouse = Add("Maus & Tastatur teilen",
            "Eine Maus und Tastatur für mehrere PCs: Maus über die Bildschirmkante schieben, Strg+Alt+F1–F4, Zwischenablage teilen.",
            current.MouseKeyboard);
        _shared = Add("Gemeinsame Profile über mehrere PCs",
            "Im Profil-Editor die Bildschirme auf die PCs verteilen. Beim Aktivieren werden alle beteiligten PCs gleichzeitig umgeschaltet.",
            current.SharedProfiles);
        _links = Add("Profile verknüpfen",
            "Ein Profil hier mit einem Profil auf einem anderen PC verknüpfen: Aktivierst du es hier, aktiviert der andere PC automatisch sein verknüpftes Profil.",
            current.ProfileLinks);

        y += S(4);
        Controls.Add(MakeLabel(
            "Für „Gemeinsame Profile“ und „Profile verknüpfen“ müssen die PCs verbunden sein (gleicher Schlüssel im Reiter „Andere PCs“) " +
            "und die Funktion auf allen beteiligten PCs eingeschaltet haben.",
            Small, TextDim, new Point(left, y), w, S(50)));
        y += S(58);

        ClientSize = new Size(left * 2 + w, y + S(56));
        var ok = new Btn("Speichern", primary: true) { Width = S(120) };
        var cancel = new Btn("Abbrechen") { Width = S(110) };
        ok.Location = new Point(ClientSize.Width - S(24) - ok.Width, ClientSize.Height - S(20) - ok.Height);
        cancel.Location = new Point(ok.Left - S(10) - cancel.Width, ok.Top);
        ok.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        cancel.Click += (_, _) => { DialogResult = DialogResult.Cancel; Close(); };
        Controls.Add(ok);
        Controls.Add(cancel);

        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } };
    }
}
