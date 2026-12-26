using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace eWeb.Setup;

/// <summary>The look that both windows share.</summary>
internal abstract class DarkWindow : Form
{
    protected static readonly Color Back = Color.FromArgb(16, 18, 27), Field = Color.FromArgb(30, 33, 46), Accent = Color.FromArgb(108, 92, 231), Soft = Color.FromArgb(170, 175, 195);

    protected DarkWindow(string title)
    {
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = title;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font = new Font("Segoe UI", 9.75f);
        (BackColor, ForeColor) = (Back, Color.White);
        (FormBorderStyle, MaximizeBox, StartPosition) = (FormBorderStyle.FixedDialog, false, FormStartPosition.CenterScreen);
    }

    protected Label AddText(string text, int top, int height = 24, float size = 9.75f, Color? color = null)
    {
        var label = new Label { Text = text, Location = new Point(28, top), Size = new Size(464, height), Font = new Font("Segoe UI", size), ForeColor = color ?? Color.White, UseMnemonic = false };
        Controls.Add(label);
        return label;
    }

    protected CheckBox AddChoice(string text, int top, bool isChecked)
    {
        var box = new CheckBox { Text = text, Location = new Point(30, top), Size = new Size(460, 26), Checked = isChecked };
        Controls.Add(box);
        return box;
    }

    protected Button AddButton(string text, int left, int top, int width, bool isMain, EventHandler clicked)
    {
        var button = new Button { Text = text, Location = new Point(left, top), Size = new Size(width, 36), FlatStyle = FlatStyle.Flat, BackColor = isMain ? Accent : Field, ForeColor = Color.White };
        button.FlatAppearance.BorderSize = 0;
        button.Click += clicked;
        Controls.Add(button);
        return button;
    }

    /// <summary>Runs something away from the window and reports what went wrong.</summary>
    protected async Task<bool> RunAsync(Installation installation, Action action)
    {
        while (!installation.WaitUntilClosed(TimeSpan.Zero))
            if (MessageBox.Show(this, "eWeb is open. Close it, then try again.", Text, MessageBoxButtons.RetryCancel, MessageBoxIcon.Information) != DialogResult.Retry) return false;
        foreach (Control control in Controls) if (control is not Label and not ProgressBar) control.Enabled = false;
        ControlBox = false;
        try { await Task.Run(action); return true; }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        finally
        {
            ControlBox = true;
            foreach (Control control in Controls) control.Enabled = true;
        }
    }
}

internal sealed class SetupWindow : DarkWindow
{
    public SetupWindow(Installation installation) : base("eWeb Setup")
    {
        ClientSize = new Size(520, 366);
        var current = installation.Version;
        AddText("eWeb " + Application.ProductVersion.Split('+')[0], 22, 44, 20);
        AddText(current is null ? "Your Web. Your Rules." : $"Version {current} is installed. Your data stays as it is.", 66, color: Soft);
        AddText("Folder", 108, color: Soft);
        var folder = new TextBox { Text = installation.Folder, Location = new Point(32, 134), Size = new Size(358, 26), BackColor = Field, ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle, ReadOnly = current is not null };
        Controls.Add(folder);
        var browse = AddButton("Browse", 400, 129, 92, false, (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { Description = "Choose where eWeb gets a folder of its own" };
            if (dialog.ShowDialog(this) == DialogResult.OK) folder.Text = Path.Combine(dialog.SelectedPath, "eWeb");
        });
        browse.Visible = current is null;
        var menu = AddChoice("Add to the Start menu", 176, true);
        var desktop = AddChoice("Add to the desktop", 204, current is null);
        var opens = AddChoice("Open eWeb afterwards", 232, true);
        var bar = new ProgressBar { Location = new Point(32, 272), Size = new Size(460, 8), Visible = false };
        Controls.Add(bar);

        async void Finish(Installation target, Action action)
        {
            bar.Visible = true;
            if (!await RunAsync(target, action)) { bar.Visible = false; return; }
            if (opens.Checked) Program.Start(target.Program, "");
            else MessageBox.Show(this, "eWeb is ready.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }

        AddButton(current is null ? "Install" : "Update", 372, 304, 120, true, (_, _) =>
        {
            Installation target;
            try { target = new Installation(folder.Text.Trim()); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { MessageBox.Show(this, "This is not a folder.", Text); return; }
            var (inMenu, onDesktop) = (menu.Checked, desktop.Checked);
            Finish(target, () => target.Install(inMenu, onDesktop, done => BeginInvoke(new Action(() => bar.Value = done))));
        });
        if (installation.PreviousVersion is { } previous) AddButton("Go back to " + previous, 32, 304, 200, false, (_, _) => Finish(installation, installation.GoBack));
    }
}

internal sealed class RemoveWindow : DarkWindow
{
    public RemoveWindow(Installation installation) : base("Remove eWeb")
    {
        ClientSize = new Size(520, 236);
        AddText("Remove eWeb " + installation.Version, 22, 40, 17);
        AddText("The program, its shortcuts and its entries in Windows are removed.", 68, color: Soft);
        var data = AddChoice("Also delete all profiles, passwords, bookmarks and history", 108, false);
        AddButton("Cancel", 240, 174, 120, false, (_, _) => Close());
        AddButton("Remove", 372, 174, 120, true, async (_, _) =>
        {
            var withData = data.Checked;
            if (withData && MessageBox.Show(this, "Your passwords, bookmarks and history cannot be recovered afterwards.", Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            if (!await RunAsync(installation, () => installation.Delete(withData))) return;
            MessageBox.Show(this, "eWeb was removed.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        });
    }
}