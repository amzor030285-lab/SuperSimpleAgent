using System;
using System.Windows;

namespace SuperSimpleAgentGUI
{
    /// <summary>
    /// Modal confirmation for a tool call. The full argument text stays in a
    /// read-only, scrollable monospace box - nothing is clipped to fit a MessageBox.
    /// The focus starts on No (the safe answer), so Enter and Space deny; Esc denies
    /// as well, and approving takes an explicit click on Yes.
    /// </summary>
    public partial class ApprovalDialog : Window
    {
        public ApprovalDialog(string toolName, string arguments, string confidence)
        {
            InitializeComponent();

            approvalToolName.Text = ToolApproval.RunToolPrefix + (toolName ?? string.Empty);
            approvalArguments.Text = arguments ?? string.Empty;

            if (string.IsNullOrEmpty(confidence))
                approvalConfidence.Visibility = Visibility.Collapsed;
            else
                approvalConfidence.Text = ToolApproval.ConfidencePrefix + confidence;

            Loaded += ApprovalDialog_Loaded;
        }

        private void ApprovalDialog_Loaded(object sender, RoutedEventArgs e)
        {
            approvalNoButton.Focus();
        }

        private void YesButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void NoButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
