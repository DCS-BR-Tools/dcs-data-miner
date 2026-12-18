namespace Extractor;

public sealed class ConnectionWorkflow
{
    public bool? GuiConnected { get; private set; }
    public bool MissionConnected { get; private set; }
    public bool SelectionPage { get; private set; }
    public bool SetupExpanded { get; private set; }
    public bool ShowSetup => GuiConnected == false || SetupExpanded;
    public bool CanContinue => GuiConnected == true && MissionConnected;

    public void BeginCheck()
    {
        GuiConnected = null;
        MissionConnected = false;
        SelectionPage = false;
        SetupExpanded = false;
    }

    public void CompleteCheck(bool guiConnected, bool missionConnected)
    {
        GuiConnected = guiConnected;
        MissionConnected = missionConnected;
        SetupExpanded = false;
        SelectionPage = CanContinue;
    }

    public void ShowConnection() => SelectionPage = false;

    public void Continue()
    {
        if (CanContinue) SelectionPage = true;
    }

    public void ToggleSetup() => SetupExpanded = !SetupExpanded;
}
