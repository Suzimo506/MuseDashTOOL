using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MdModManager.Models;
using MdModManager.Services;

namespace MdModManager.ViewModels;

public sealed partial class TeamMemberRow : ObservableObject
{
    public string Name { get; }
    public string Initial => StringInfo.GetNextTextElement(Name);
    public AvatarRef? Portrait { get; }
    public string Titles { get; }
    public string Duties { get; }
    public string DetailsLabel => $"{Name} · {I18nService.Instance[Expanded ? "Team_Hide" : "Team_Show"]}";

    internal TeamMemberRow(TimingZoneService.TeamMember member)
    {
        var text = I18nService.Instance;
        Name = string.IsNullOrWhiteSpace(member.Name) ? text["Team_Unnamed"] : member.Name.Trim();
        Portrait = member.Avatar;
        Titles = string.Join(" · ", member.Roles.Select(role => text["Manage_" + role]));
        Duties = string.Join("\n", member.Roles.Select(role => text["Team_Duties_" + role]));
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(DetailsLabel))]
    private bool _expanded;
    [RelayCommand] private void ToggleDetails() => Expanded = !Expanded;
}

public partial class SettingsViewModel
{
    [ObservableProperty] private TeamMemberRow[] _teamMembers = [];
    [ObservableProperty] private string _teamStatus = "";
    [ObservableProperty] private bool _teamFailed;
    private CancellationTokenSource? _teamLoad;

    internal void StopTeamLoad()
    {
        _teamLoad?.Cancel();
        _teamLoad = null;
    }

    [RelayCommand]
    private async Task LoadTeamAsync()
    {
        if (!IsTeam || _teamLoad != null) return;
        using var request = _teamLoad = new CancellationTokenSource();
        TeamFailed = false;
        TeamMembers = [];
        TeamStatus = I18nService.Instance["Detail_Loading"];
        try
        {
            var members = await TimingZoneService.TeamAsync(request.Token);
            if (request.IsCancellationRequested) return;
            TeamMembers = members.Select(member => new TeamMemberRow(member)).ToArray();
            TeamStatus = members.Length == 0 ? I18nService.Instance["Team_Empty"] : "";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            RuntimeLog.Write("ManagementTeam", ex.GetType().Name);
            TeamStatus = I18nService.Instance["Team_Failed"];
            TeamFailed = true;
        }
        finally
        {
            if (_teamLoad == request) _teamLoad = null;
        }
    }
}
