using System.Windows;

namespace LocalAIHub.Views;

public partial class PipelineTabView : System.Windows.Controls.UserControl
{
    public PipelineTabView()
    {
        InitializeComponent();
    }

    private MainWindow? Host => Window.GetWindow(this) as MainWindow;

    private void PipelineStartQueueBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineStartQueue_Click();
    private void PipelineStopBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineStop_Click();
    private void PipelineRefreshBtn_Click(object sender, RoutedEventArgs e) => Host?.RefreshPipelineUi();
    private void PipelineModeFullBtn_Click(object sender, RoutedEventArgs e) => Host?.SetPipelineInputMode(hybrid: false);
    private void PipelineModeHybridBtn_Click(object sender, RoutedEventArgs e) => Host?.SetPipelineInputMode(hybrid: true);
    private void PipelineGoalHelpBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineToggleGoalHelp_Click();
    private void PipelineInsertGoalTemplateBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineInsertGoalTemplate_Click();
    private void PipelineCopyHybridBootstrapBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineCopyHybridBootstrap_Click();
    private void PipelineCopyCloudSpecPromptBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineCopyCloudSpecPrompt_Click();
    private void PipelineGoToEngineBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineNavigateToAgents_Click("engine");
    private void PipelineGoToMcpBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineNavigateToAgents_Click("subagent");
    private void PipelineCopyPiInstallBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineCopyPiInstall_Click();
    private void PipelineBrowseRepoBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineBrowseFolder_Click("repo");
    private void PipelineBrowseHybridRepoBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineBrowseFolder_Click("hybrid_repo");
    private void PipelineBrowseSpecDirBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineBrowseFolder_Click("spec_dir");
    private void PipelineEnqueueStartBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineEnqueue_Click(startImmediately: true);
    private void PipelineEnqueueOnlyBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineEnqueue_Click(startImmediately: false);
    private void PipelineHybridManualStartBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineEnqueueHybridManual_Click(startImmediately: true);
    private void PipelineHybridManualQueueBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineEnqueueHybridManual_Click(startImmediately: false);
    private void PipelineApproveResumeBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineApproveSelected_Click();
    private void PipelineOpenSpecBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineOpenSelectedArtifact_Click("SPEC.md");
    private void PipelineOpenTasksBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineOpenSelectedArtifact_Click("TASKS.md");
    private void PipelineOpenReviewBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineOpenSelectedArtifact_Click("REVIEW.md");
    private void PipelineOpenWorktreeBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineOpenSelectedWorktree_Click();
    private void PipelineCopyMergeBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineCopyMergeCmd_Click();
    private void PipelineClearLogBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineClearLog_Click();
    private void PipelineClearFinishedBtn_Click(object sender, RoutedEventArgs e) => Host?.PipelineClearFinished_Click();
}
