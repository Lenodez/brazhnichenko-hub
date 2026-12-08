using System.Windows;
using System.Windows.Controls;

namespace LocalAIHub.Views;

public partial class AgentsAndApiTabView : System.Windows.Controls.UserControl
{
    public AgentsAndApiTabView()
    {
        InitializeComponent();
    }

    private MainWindow? Host => Window.GetWindow(this) as MainWindow;

    private void AgentsModeSubagentBtn_Click(object sender, RoutedEventArgs e) => Host?.SetAgentsSubMode("subagent");
    private void AgentsModeEngineBtn_Click(object sender, RoutedEventArgs e) => Host?.SetAgentsSubMode("engine");
    private void AgentsConnectAllBtn_Click(object sender, RoutedEventArgs e) => Host?.AgentsConnectAllDetected_Click(sender, e);
    private void AgentsRefreshHarnessesBtn_Click(object sender, RoutedEventArgs e) => Host?.RefreshAgentsAndApiUi();
    private void AgentsScriptMdBtn_Click(object sender, RoutedEventArgs e) => Host?.SetAgentsDelegationScriptMode("markdown");
    private void AgentsScriptPyBtn_Click(object sender, RoutedEventArgs e) => Host?.SetAgentsDelegationScriptMode("python");
    private void AgentsCopyScriptBtn_Click(object sender, RoutedEventArgs e) => Host?.AgentsCopyDelegationScript_Click(sender, e);
    private void AgentsSaveScriptBtn_Click(object sender, RoutedEventArgs e) => Host?.AgentsSaveDelegationScript_Click(sender, e);

    private void EngineModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => Host?.EngineModelCombo_SelectionChanged(sender, e);
    private void EngineBackendCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => Host?.EngineBackendCombo_SelectionChanged(sender, e);
    private void EngineContextCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => Host?.EngineContextCombo_SelectionChanged(sender, e);
    private void EngineStartBtn_Click(object sender, RoutedEventArgs e) => Host?.EngineStartBtn_Click(sender, e);
    private void EngineStopBtn_Click(object sender, RoutedEventArgs e) => Host?.EngineStopBtn_Click(sender, e);
    private void EnginePingBtn_Click(object sender, RoutedEventArgs e) => Host?.EnginePingBtn_Click(sender, e);
    private void EngineOpenWebUiBtn_Click(object sender, RoutedEventArgs e) => Host?.EngineOpenWebUiBtn_Click(sender, e);
    private void EngineOpenBrowserCheck_Changed(object sender, RoutedEventArgs e) => Host?.EngineOpenBrowserCheck_Changed(sender, e);
    private void EngineEffortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => Host?.EngineEffortCombo_SelectionChanged(sender, e);
    private void EngineAntiLoopCheck_Changed(object sender, RoutedEventArgs e) => Host?.EngineAntiLoopCheck_Changed(sender, e);
    private void EngineQwen4LoopCheck_Changed(object sender, RoutedEventArgs e) => Host?.EngineQwen4LoopCheck_Changed(sender, e);
    private void EngineMinimizeTrayBtn_Click(object sender, RoutedEventArgs e) => Host?.EngineMinimizeTrayBtn_Click(sender, e);
    private void EngineCopyOpenAiUrlBtn_Click(object sender, RoutedEventArgs e) => Host?.EngineCopyEndpoint_Click("openai");
    private void EngineCopyAnthropicUrlBtn_Click(object sender, RoutedEventArgs e) => Host?.EngineCopyEndpoint_Click("anthropic");
    private void EngineCopyCliFlagBtn_Click(object sender, RoutedEventArgs e) => Host?.EngineCopyEndpoint_Click("cli");
    private void EngineSnipOpenAiBtn_Click(object sender, RoutedEventArgs e) => Host?.SetEngineSnippetTarget("openai");
    private void EngineSnipClaudeBtn_Click(object sender, RoutedEventArgs e) => Host?.SetEngineSnippetTarget("claude_code");
    private void EngineSnipCodexBtn_Click(object sender, RoutedEventArgs e) => Host?.SetEngineSnippetTarget("codex_cli");
    private void EngineSnipClineBtn_Click(object sender, RoutedEventArgs e) => Host?.SetEngineSnippetTarget("cline_opencode");
    private void EngineSnipFreeHandBtn_Click(object sender, RoutedEventArgs e) => Host?.SetEngineSnippetTarget("freehand");
    private void EngineCopySnippetBtn_Click(object sender, RoutedEventArgs e) => Host?.EngineCopySnippet_Click(sender, e);
    private void EngineGuideCopyCmdBtn_Click(object sender, RoutedEventArgs e) => Host?.EngineGuideCopyCmd_Click(sender, e);
    private void EngineGuideApplyCtxBtn_Click(object sender, RoutedEventArgs e) => Host?.EngineGuideApplyCtx_Click(sender, e);
    private void EngineGuideCloseBtn_Click(object sender, RoutedEventArgs e) => Host?.EngineGuideClose_Click(sender, e);
}
