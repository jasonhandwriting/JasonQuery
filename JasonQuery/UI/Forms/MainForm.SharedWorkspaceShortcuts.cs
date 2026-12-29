using JasonQuery.Core.Config;
using JasonQuery.UI.LeftPanel;
using System;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    //MainForm owns F6/F7/F8/F9 shortcuts for the shared left workspace.
    public partial class MainForm
    {
        private SharedWorkspaceShortcutMessageFilter _sharedWorkspaceShortcutMessageFilter;

        private void InitializeSharedWorkspaceShortcuts()
        {
            if (_sharedWorkspaceShortcutMessageFilter != null)
            {
                return;
            }

            _sharedWorkspaceShortcutMessageFilter = new SharedWorkspaceShortcutMessageFilter(this);

            Application.AddMessageFilter(_sharedWorkspaceShortcutMessageFilter);

            Disposed += MainFormSharedWorkspaceShortcutsDisposed;
        }

        private void MainFormSharedWorkspaceShortcutsDisposed(object sender, EventArgs e)
        {
            Disposed -= MainFormSharedWorkspaceShortcutsDisposed;

            var filter = _sharedWorkspaceShortcutMessageFilter;

            _sharedWorkspaceShortcutMessageFilter = null;

            if (filter != null)
            {
                Application.RemoveMessageFilter(filter);
            }
        }

        private bool TrySelectSharedAutoReplaceFromShortcut()
        {
            if (IsDisposed || Disposing || !tabControl1.Visible
                || c1SplitContainerMainWorkspace.IsDisposed
                || !c1SplitContainerMainWorkspace.Visible
                || c1DockingTabLeftPanel.IsDisposed
                || c1GridSharedAutoReplace.IsDisposed
                || !LeftPanelAvailabilityPolicy.Resolve(CaptureLeftPanelContext()).IsEnabled(LeftPanelPage.AutoReplace))
            {
                return false;
            }

            var table = _sharedAutoReplaceState.WorkingTable;

            if (table == null || !tabLeftAutoReplace.TabVisible
                || !ReferenceEquals(c1GridSharedAutoReplace.DataSource, table))
            {
                return false;
            }

            if (!_sharedWorkspaceLeftPanelVisible)
            {
                SetSharedWorkspaceLeftPanelVisible(true);
            }

            c1DockingTabLeftPanel.SelectedTab = tabLeftAutoReplace;

            return true;
        }

        private bool TrySelectSharedSchemaExplorerFromShortcut()
        {
            if (IsDisposed || Disposing || !tabControl1.Visible
                || c1SplitContainerMainWorkspace.IsDisposed
                || !c1SplitContainerMainWorkspace.Visible
                || c1DockingTabLeftPanel.IsDisposed
                || tabLeftSchemaExplorer.IsDisposed
                || c1GridSharedSchemaExplorer.IsDisposed
                || !tabLeftSchemaExplorer.TabVisible
                || !LeftPanelAvailabilityPolicy.Resolve(CaptureLeftPanelContext()).IsEnabled(LeftPanelPage.SchemaInformation))
            {
                return false;
            }

            if (!_sharedWorkspaceLeftPanelVisible)
            {
                SetSharedWorkspaceLeftPanelVisible(true);
            }

            c1DockingTabLeftPanel.SelectedTab = tabLeftSchemaExplorer;

            return true;
        }

        private bool TrySelectSharedTabListFromShortcut()
        {
            if (IsDisposed || Disposing || !tabControl1.Visible || c1SplitContainerMainWorkspace.IsDisposed
                || !c1SplitContainerMainWorkspace.Visible || c1DockingTabLeftPanel.IsDisposed
                || !LeftPanelAvailabilityPolicy.Resolve(CaptureLeftPanelContext()).IsEnabled(LeftPanelPage.TabList))
            {
                return false;
            }

            //The left pane can be hidden internally during initialization; this does not introduce a user-facing collapse/expand command.
            if (!_sharedWorkspaceLeftPanelVisible)
            {
                SetSharedWorkspaceLeftPanelVisible(true);
            }

            c1DockingTabLeftPanel.SelectedTab = tabLeftTabList;
            return true;
        }

        private bool TrySelectSharedSqlNavigatorFromShortcut()
        {
            if (!AppConfigHelper.EnableSqlNavigator || IsDisposed || Disposing || !tabControl1.Visible
                || c1SplitContainerMainWorkspace.IsDisposed || !c1SplitContainerMainWorkspace.Visible
                || c1DockingTabLeftPanel.IsDisposed || c1GridSharedSqlNavigator.IsDisposed
                || !_sharedSqlNavigatorInitialized || _sharedSqlNavigatorRefreshing || _sharedSqlNavigatorDemanding
                || _sharedSqlNavigatorApplyingLayout || _deferFileOpeningPaint
                || !LeftPanelAvailabilityPolicy.Resolve(CaptureLeftPanelContext()).IsEnabled(LeftPanelPage.SqlList))
            {
                return false;
            }

            RefreshSharedSqlNavigator();

            if (!tabLeftSqlNavigator.TabVisible)
            {
                return false;
            }

            if (!_sharedWorkspaceLeftPanelVisible)
            {
                SetSharedWorkspaceLeftPanelVisible(true);
            }

            if (c1DockingTabLeftPanel.SelectedTab == tabLeftSqlNavigator)
            {
                //A repeated F9 explicitly rebuilds an invalidated current document.
                EnsureSharedSqlNavigatorCurrent();
            }
            else
            {
                //SelectedTabChanged owns the same demand route as a mouse selection.
                c1DockingTabLeftPanel.SelectedTab = tabLeftSqlNavigator;
            }

            return true;
        }

        private sealed class SharedWorkspaceShortcutMessageFilter : IMessageFilter
        {
            private const int WmKeyDown = 0x0100;
            private readonly MainForm _owner;

            internal SharedWorkspaceShortcutMessageFilter(MainForm owner)
            {
                _owner = owner;
            }

            public bool PreFilterMessage(ref Message message)
            {
                //Observe actual splitter input without consuming or redirecting mouse/key messages.
                _owner.ObserveSharedWorkspaceSplitterInput(message);

                //Accept only unmodified workspace function keys.
                if (message.Msg != WmKeyDown || Control.ModifierKeys != Keys.None)
                {
                    return false;
                }

                var keyData = (Keys)message.WParam.ToInt32();

                if (keyData != Keys.F6 && keyData != Keys.F7 && keyData != Keys.F8 && keyData != Keys.F9)
                {
                    return false;
                }

                //Do not intercept input from other windows, modal dialogs or disposed MainForms.
                if (_owner.IsDisposed || _owner.Disposing || !_owner.ContainsFocus)
                {
                    return false;
                }

                switch (keyData)
                {
                    case Keys.F6:
                        {
                            _owner.TrySelectSharedAutoReplaceFromShortcut();
                            return true;
                        }
                    case Keys.F7:
                        {
                            _owner.TrySelectSharedSchemaExplorerFromShortcut();
                            return true;
                        }
                    case Keys.F8:
                        {
                            _owner.TrySelectSharedTabListFromShortcut();
                            return true;
                        }
                    case Keys.F9:
                        {
                            _owner.TrySelectSharedSqlNavigatorFromShortcut();
                            return true;
                        }
                    default:
                        {
                            return false;
                        }
                }
            }
        }
    }
}
