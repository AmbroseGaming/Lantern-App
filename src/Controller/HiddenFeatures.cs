using System.Text.Json;

namespace Lantern;

// Working features with no button for now. Each one waits for a missing part:
// inventory needs automatic reports from other PCs, deployment needs an installer.
// The self-tests and the lab test still cover them. Add a button that calls one of these to bring it back.
sealed partial class Dashboard
{
    async Task RunSafetyLab()
    {
        var results=new List<string>();
        status.Text="Running isolated loopback tests…";
        try
        {
            await Task.Run(()=>PairingLab.Run(results.Add));
            status.Text=$"Safety lab passed {results.Count} checks.";
        }
        catch(Exception ex){status.Text=$"Safety lab stopped after {results.Count} checks. {ex.Message}";}
    }
    void OpenInventory()
    {
        if(snapshot==null)return;
        try
        {
            var storage=new FleetLibrary(FleetLibrary.DefaultFolder,snapshot.Computer);
            using var browser=new FleetWindow(snapshot,saved,storage){Icon=Icon};
            if(browser.ShowDialog(this)!=DialogResult.OK||browser.Selected==null)return;
            saved=browser.Selected;
            changes=Difference.Compare(snapshot,saved);
            SwitchView(View.Changes);
        }
        catch(Exception ex) when (ex is IOException or InvalidDataException or JsonException or
            System.Security.Cryptography.CryptographicException or UnauthorizedAccessException)
        {
            LanternBox.Show(this,"Cannot load saved reports. No data was replaced. "+ex.Message,
                "Fleet inventory",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }
    void PlanFleet()
    {
        if(snapshot==null){status.Text="Wait for the local scan to finish.";return;}
        try
        {
            var store=new FleetLibrary(FleetLibrary.DefaultFolder,snapshot.Computer);
            using var form=new PlanWindow([snapshot,..store.Saved],null){Icon=Icon};
            form.ShowDialog(this);
        }
        catch(Exception ex){status.Text="Could not load deployment reports. "+ex.Message;}
    }
    void Import()
    {
        if(snapshot==null)return;
        using var picker=new OpenFileDialog{Filter="Lantern inventory|*.json",Title="Compare with saved software inventory"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        try
        {
            using var input=File.OpenRead(picker.FileName);
            saved=Difference.Load(input);
            changes=Difference.Compare(snapshot,saved);
            SwitchView(View.Changes);
        }
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            LanternBox.Show(this,"Choose a valid Lantern inventory JSON file up to 8 MiB.","Cannot compare",
                MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }
    void Export()
    {
        if(snapshot==null)return;
        using var picker=new SaveFileDialog{FileName="Lantern-inventory.json",Filter="JSON|*.json",Title="Save full local inventory"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        try{File.WriteAllText(picker.FileName,snapshot.ToJson());status.Text="Full inventory saved.";}
        catch(Exception ex) when (ex is IOException or UnauthorizedAccessException){status.Text=ex.Message;}
    }
}
