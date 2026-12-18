using JasonLibrary.Core;
using JasonQuery.Core.QueryEngine.Editor.Editing.AutoReplace;
using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class QueryForm
    {
        //Injected by MainForm before this editor is hosted or loaded.
        //Resolve the current published map at each trigger, never cache a copy.
        internal Func<IDictionary<string, string>> SharedAutoReplaceMapProvider { get; set; }

        private void HandleAutoReplaceOnSpaceKeyUp(KeyEventArgs e)
        {
            if (!MyLibrary.EnableAutoReplace || e.KeyCode != Keys.Space || e.Control)
            {
                return;
            }

            var map = SharedAutoReplaceMapProvider?.Invoke();

            if (map == null || map.Count == 0)
            {
                return;
            }

            var context = new EditorAutoReplaceContext
            {
                Editor = editor,
                AutoReplaceMap = map
            };

            _editorAutoReplaceService.TryHandleSpaceKeyUp(context, e);
        }
    }
}
