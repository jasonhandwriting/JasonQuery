using JasonLibrary.Core;
using JasonLibrary.UI.Controls.Stylers;
using ScintillaNET;
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace JasonLibrary.UI.Controls
{
    public sealed class ScintillaEditor : Scintilla
    {
        public ScintillaEditor()
        {
            _styler = null;

            TextChanged += WordOccurrenceHighlights_TextChanged;
            UpdateUI += WordOccurrenceHighlights_UpdateUI;
        }

        #region Private Fields

        //Indicator 17 is reserved for DoubleClick occurrences, not an edit selection.
        //Keep the Options preview (8), SQL error (11) and Find/Replace (16) independent.
        private const int WordOccurrenceIndicator = 17;
        private int _wordOccurrenceStart = -1;
        private int _wordOccurrenceEnd = -1;
        private Func<string> _wordOccurrenceColorProvider;

        private int _lastCaretPos;
        private ScintillaStyler _styler;
        #endregion

        #region Private Methods
        private void Reset()
        {
            StyleResetDefault();

            //20190314 變更字型
            if (string.IsNullOrEmpty(MyLibrary.QueryEditorFontName))
            {
                MyLibrary.QueryEditorFontName = "Consolas";
            }

            Styles[Style.Default].Font = MyLibrary.QueryEditorFontName;
            Styles[Style.Default].Size = MyLibrary.QueryEditorFontSize; //設定預設的字型大小
            StyleClearAll();

            _styler?.RemoveStyle(this);

            SetKeywords(0, string.Empty);
            SetKeywords(1, string.Empty);
            SetKeywords(2, string.Empty);
            SetKeywords(3, string.Empty);
            SetKeywords(4, string.Empty);

            //Some base styles
            IndentationGuides = IndentView.LookBoth;
            Styles[Style.BraceLight].BackColor = Color.LightGray;
            Styles[Style.BraceLight].ForeColor = Color.BlueViolet;
            Styles[Style.BraceBad].ForeColor = Color.Red;
        }
        #endregion

        #region Public Properties
        public ScintillaStyler Styler
        {
            get => _styler;
            set
            {
                Reset();

                _styler = value;

                if (_styler == null)
                {
                    SetCodeFolding(false);
                    SetLineNumbering(false);
                    SetBraceMatching(false);
                    SetAutoIndent(false);
                }
                else
                {
                    Lexer = _styler.Lexer;
                    SetCodeFolding(_styler.CodeFolding);
                    SetLineNumbering(_styler.ShowLineNumbers);
                    SetBraceMatching(_styler.BraceMatching);
                    SetAutoIndent(_styler.AutoIndent);
                    _styler.ApplyStyle(this);
                    _styler.SetKeywords(this);
                }
            }
        }
        #endregion

        #region Public Methods
        public void EnableWordOccurrenceHighlights(Func<string> colorProvider = null)
        {
            _wordOccurrenceColorProvider = colorProvider;

            //Register only the shared handler once. Existing form-specific handlers are independent.
            DoubleClick -= WordOccurrenceHighlights_DoubleClick;
            DoubleClick += WordOccurrenceHighlights_DoubleClick;
        }

        public void HighlightWordOccurrences(int position, string colorHtml)
        {
            ClearWordOccurrenceHighlights();

            if (position < 0 || position > TextLength)
            {
                return;
            }

            //Scintilla's native positions are UTF-8 byte offsets, whereas DoubleClick.Position and Lines[].Position are UTF-16 offsets. Stay in native coordinates after this single conversion (including for supplementary characters on the clicked line).
            var nativePosition = GetWordOccurrenceBytePosition(position);
            var wordStart = DirectMessage(SCI_WORDSTARTPOSITION, new IntPtr(nativePosition), new IntPtr(1)).ToInt32();
            var wordEnd = DirectMessage(SCI_WORDENDPOSITION, new IntPtr(nativePosition), new IntPtr(1)).ToInt32();
            var documentLength = DirectMessage(SCI_GETLENGTH, IntPtr.Zero, IntPtr.Zero).ToInt32();

            //A native mouse hit can lie on the right edge of the selected word. Accept that edge only when the control already selected exactly that word.
            if (wordEnd <= nativePosition && (Selections.Count != 1
                || DirectMessage(SCI_GETSELECTIONSTART, IntPtr.Zero, IntPtr.Zero).ToInt32() != wordStart
                || DirectMessage(SCI_GETSELECTIONEND, IntPtr.Zero, IntPtr.Zero).ToInt32() != wordEnd))
            {
                return;
            }

            if (wordStart > nativePosition || wordEnd <= wordStart || wordEnd > documentLength)
            {
                return;
            }

            //One native selection is the only target of Copy, Cut, Delete, Paste and typing.
            //Do not change the editor's independent MultipleSelection setting.
            SetSelection(new NativeWordRange(wordStart, wordEnd));

            var word = SelectedText;

            if (string.IsNullOrEmpty(word))
            {
                return;
            }

            var previousIndicator = IndicatorCurrent;
            var previousValue = IndicatorValue;
            var previousSearchFlags = SearchFlags;
            var previousTargetStart = DirectMessage(SCI_GETTARGETSTART, IntPtr.Zero, IntPtr.Zero);
            var previousTargetEnd = DirectMessage(SCI_GETTARGETEND, IntPtr.Zero, IntPtr.Zero);
            var bytes = System.Text.Encoding.UTF8.GetBytes(word);
            var searchBuffer = IntPtr.Zero;

            _wordOccurrenceStart = wordStart;
            _wordOccurrenceEnd = wordEnd;

            try
            {
                var indicator = Indicators[WordOccurrenceIndicator];

                indicator.Style = IndicatorStyle.StraightBox;
                indicator.ForeColor = ColorTranslator.FromHtml(colorHtml);
                indicator.Under = true;
                indicator.Alpha = 135;
                indicator.OutlineAlpha = 200;

                IndicatorCurrent = WordOccurrenceIndicator;
                IndicatorValue = 1;
                SearchFlags = SearchFlags.WholeWord;

                //One native, literal, case-insensitive whole-word scan. Reuse the encoded word, not an uppercase copy of the whole document or per-match strings.
                searchBuffer = Marshal.AllocHGlobal(bytes.Length);
                Marshal.Copy(bytes, 0, searchBuffer, bytes.Length);

                var next = 0;

                while (next < documentLength)
                {
                    TargetWholeDocument();
                    DirectMessage(SCI_SETTARGETSTART, new IntPtr(next), IntPtr.Zero);

                    var matchStart = DirectMessage(SCI_SEARCHINTARGET, new IntPtr(bytes.Length), searchBuffer).ToInt32();

                    if (matchStart < 0)
                    {
                        break;
                    }

                    var matchEnd = DirectMessage(SCI_GETTARGETEND, IntPtr.Zero, IntPtr.Zero).ToInt32();

                    if (matchStart < next || matchEnd <= matchStart || matchEnd > documentLength)
                    {
                        ClearWordOccurrenceHighlights();

                        return;
                    }

                    IndicatorFillRange(new NativeWordRange(matchStart, matchEnd));

                    next = matchEnd;
                }
            }
            catch
            {
                ClearWordOccurrenceHighlights();

                throw;
            }
            finally
            {
                if (searchBuffer != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(searchBuffer);
                }

                DirectMessage(SCI_SETTARGETSTART, previousTargetStart, IntPtr.Zero);
                DirectMessage(SCI_SETTARGETEND, previousTargetEnd, IntPtr.Zero);

                SearchFlags = previousSearchFlags;
                IndicatorCurrent = previousIndicator;
                IndicatorValue = previousValue;
            }
        }

        public void ClearWordOccurrenceHighlights()
        {
            if (_wordOccurrenceStart < 0)
            {
                return;
            }

            //Retire our visual state before the indicator change can notify the control.
            _wordOccurrenceStart = -1;
            _wordOccurrenceEnd = -1;

            var previousIndicator = IndicatorCurrent;
            var previousValue = IndicatorValue;

            try
            {
                IndicatorCurrent = WordOccurrenceIndicator;

                DirectMessage(SCI_INDICATORCLEARRANGE, IntPtr.Zero, DirectMessage(SCI_GETLENGTH, IntPtr.Zero, IntPtr.Zero));
            }
            finally
            {
                IndicatorCurrent = previousIndicator;
                IndicatorValue = previousValue;
            }
        }

        public void ValidateWordOccurrenceHighlights()
        {
            if (_wordOccurrenceStart < 0)
            {
                return;
            }

            if (Selections.Count != 1
                || DirectMessage(SCI_GETSELECTIONSTART, IntPtr.Zero, IntPtr.Zero).ToInt32() != _wordOccurrenceStart
                || DirectMessage(SCI_GETSELECTIONEND, IntPtr.Zero, IntPtr.Zero).ToInt32() != _wordOccurrenceEnd
                || DirectMessage(SCI_GETCURRENTPOS, IntPtr.Zero, IntPtr.Zero).ToInt32() != _wordOccurrenceEnd)
            {
                ClearWordOccurrenceHighlights();
            }
        }

        //These overloads intentionally take byte ranges from the native search. The public ScintillaNET character-coordinate overloads remain unchanged for other callers.
        private void SetSelection(NativeWordRange range)
        {
            DirectMessage(SCI_SETSELECTION, new IntPtr(range.End), new IntPtr(range.Start));
        }

        private void IndicatorFillRange(NativeWordRange range)
        {
            DirectMessage(SCI_INDICATORFILLRANGE, new IntPtr(range.Start), new IntPtr(range.End - range.Start));
        }

        private int GetWordOccurrenceBytePosition(int position)
        {
            //Line.Position is the cached UTF-16 offset. Find the clicked line without the wrapper's char-by-char conversion of a line containing multibyte characters.
            var low = 0;
            var high = Lines.Count - 1;

            while (low < high)
            {
                var middle = low + (high - low + 1) / 2;

                if (Lines[middle].Position <= position)
                {
                    low = middle;
                }
                else
                {
                    high = middle - 1;
                }
            }

            var line = Lines[low];
            var offset = position - line.Position;
            var byteStart = DirectMessage(SCI_POSITIONFROMLINE, new IntPtr(low), IntPtr.Zero).ToInt32();
            var byteLength = DirectMessage(SCI_LINELENGTH, new IntPtr(low), IntPtr.Zero).ToInt32();

            if (offset == 0 || byteLength == line.Length)
            {
                return byteStart + offset;
            }

            //Only the clicked multibyte line is decoded; ordinary ASCII lines need no copy.
            var text = line.Text;

            if (offset > 0 && offset < text.Length && char.IsLowSurrogate(text[offset]) && char.IsHighSurrogate(text[offset - 1]))
            {
                offset--;
            }

            return byteStart + System.Text.Encoding.UTF8.GetByteCount(text.Substring(0, offset));
        }

        private readonly struct NativeWordRange
        {
            public NativeWordRange(int start, int end)
            {
                Start = start;
                End = end;
            }

            public int Start { get; }
            public int End { get; }
        }

        public void SetCodeFolding(bool enabled)
        {
            if (enabled)
            {
                SetProperty("fold", "1");

                Margins[2].Type = MarginType.Symbol;
                Margins[2].Mask = Marker.MaskFolders;
                Margins[2].Sensitive = true;
                Margins[2].Width = 20;

                for (var i = Marker.FolderEnd; i <= Marker.FolderOpen; i++)
                {
                    Markers[i].SetForeColor(SystemColors.ControlLightLight);
                    Markers[i].SetBackColor(SystemColors.ControlDark);
                }

                Markers[Marker.Folder].Symbol = MarkerSymbol.BoxPlus;
                Markers[Marker.Folder].SetBackColor(SystemColors.ControlText);
                Markers[Marker.FolderOpen].Symbol = MarkerSymbol.BoxMinus;
                Markers[Marker.FolderEnd].Symbol = MarkerSymbol.BoxPlusConnected;
                Markers[Marker.FolderEnd].SetBackColor(SystemColors.ControlText);
                Markers[Marker.FolderMidTail].Symbol = MarkerSymbol.TCorner;
                Markers[Marker.FolderOpenMid].Symbol = MarkerSymbol.BoxMinusConnected;
                Markers[Marker.FolderSub].Symbol = MarkerSymbol.VLine;
                Markers[Marker.FolderTail].Symbol = MarkerSymbol.LCorner;

                AutomaticFold = (AutomaticFold.Show | AutomaticFold.Click | AutomaticFold.Change);
            }
            else
            {
                SetProperty("fold", "0");
                Margins[2].Width = 0;
            }
        }

        public void SetLineNumbering(bool enabled)
        {
            if (enabled)
            {
                Margins[0].Width = 24;
                TextChanged += LineNumbers_TextChanged;
            }
            else
            {
                Margins[0].Width = 0;
                TextChanged -= LineNumbers_TextChanged;
            }
        }

        public void SetBraceMatching(bool enabled)
        {
            if (enabled)
            {
                UpdateUI += BraceMatching_UpdateUI;
            }
            else
            {
                UpdateUI -= BraceMatching_UpdateUI;
            }
        }

        public void SetAutoIndent(bool enabled)
        {
            if (enabled)
            {
                InsertCheck += AutoIndent_InsertCheck;
                CharAdded += AutoIndent_CharAdded;
            }
            else
            {
                InsertCheck -= AutoIndent_InsertCheck;
                CharAdded -= AutoIndent_CharAdded;
            }
        }
        #endregion

        #region Event Handlers
        private void WordOccurrenceHighlights_DoubleClick(object sender, DoubleClickEventArgs e)
        {
            if (e.Modifiers == System.Windows.Forms.Keys.None)
            {
                HighlightWordOccurrences(e.Position, _wordOccurrenceColorProvider?.Invoke() ?? MyLibrary.ColorSelectedTextBackground);
            }
        }

        private void WordOccurrenceHighlights_TextChanged(object sender, EventArgs e)
        {
            ClearWordOccurrenceHighlights();
        }

        private void WordOccurrenceHighlights_UpdateUI(object sender, UpdateUIEventArgs e)
        {
            if ((e.Change & UpdateChange.Selection) != 0)
            {
                ValidateWordOccurrenceHighlights();
            }
        }

        private void LineNumbers_TextChanged(object sender, EventArgs e)
        {
            var maxLineNumberCharLength = Lines.Count.ToString().Length;

            //mark 以下程式碼，如果用 Ctrl+MouseWheel，按下 Enter 鍵後，才會有作用
            //if (maxLineNumberCharLength == _maxLineNumberCharLength)
            //{
            //    return;
            //}

            const int padding = 2;

            Margins[0].Width = TextWidth(Style.LineNumber, new string('9', maxLineNumberCharLength + 1)) + padding;
        }

        private void BraceMatching_UpdateUI(object sender, UpdateUIEventArgs e)
        {
            if (_styler == null || !_styler.BraceMatching)
            {
                return;
            }

            var caretPos = CurrentPosition;

            if (_lastCaretPos == caretPos)
            {
                return;
            }

            _lastCaretPos = caretPos;

            var bracePos1 = -1;

            if (caretPos > 0 && _styler.IsBrace(GetCharAt(caretPos - 1)))
            {
                bracePos1 = (caretPos - 1);
            }
            else if (_styler.IsBrace(GetCharAt(caretPos)))
            {
                bracePos1 = caretPos;
            }

            if (bracePos1 >= 0)
            {
                var bracePos2 = BraceMatch(bracePos1);

                if (bracePos2 == InvalidPosition)
                {
                    BraceBadLight(bracePos1);
                }
                else
                {
                    BraceHighlight(bracePos1, bracePos2);
                }
            }
            else
            {
                BraceHighlight(InvalidPosition, InvalidPosition);
            }
        }

        private void AutoIndent_InsertCheck(object sender, InsertCheckEventArgs e)
        {
            if (_styler != null)
            {
                if (e.Text.EndsWith("\r") || e.Text.EndsWith("\n"))
                {
                    var startPos = Lines[LineFromPosition(CurrentPosition)].Position;
                    var endPos = e.Position;
                    var curLineText = GetTextRange(startPos, (endPos - startPos));
                    var indent = Regex.Match(curLineText, "^[ \\t]*");

                    e.Text = (e.Text + indent.Value);

                    if (Regex.IsMatch(curLineText, _styler.IndentChar + "\\s*$"))
                    {
                        e.Text = (e.Text + "    ");
                    }
                }
            }
        }

        private void AutoIndent_CharAdded(object sender, CharAddedEventArgs e)
        {
            if (_styler != null)
            {
                if (_styler.IndentChar == e.Char)
                {
                    var curLine = LineFromPosition(CurrentPosition);

                    if (Lines[curLine].Text.Trim() == "}")
                    {
                        SetIndent(curLine, GetIndent(curLine) - 4);
                    }
                }
                else if (_styler.OutdentChar == e.Char)
                {
                    var curLine = LineFromPosition(CurrentPosition);

                    if (Lines[curLine].Text.Trim() == _styler.OutdentChar.ToString())
                    {
                        SetIndent(curLine, GetIndent(curLine) - 4);
                    }
                }
            }
        }
        #endregion

        #region Word Occurrence Native Messages
        private const int SCI_GETLENGTH = 2006;
        private const int SCI_GETCURRENTPOS = 2008;
        private const int SCI_GETSELECTIONSTART = 2143;
        private const int SCI_GETSELECTIONEND = 2145;
        private const int SCI_POSITIONFROMLINE = 2167;
        private const int SCI_SETTARGETSTART = 2190;
        private const int SCI_GETTARGETSTART = 2191;
        private const int SCI_SETTARGETEND = 2192;
        private const int SCI_GETTARGETEND = 2193;
        private const int SCI_SEARCHINTARGET = 2197;
        private const int SCI_WORDSTARTPOSITION = 2266;
        private const int SCI_WORDENDPOSITION = 2267;
        private const int SCI_LINELENGTH = 2350;
        private const int SCI_INDICATORFILLRANGE = 2504;
        private const int SCI_INDICATORCLEARRANGE = 2505;
        private const int SCI_SETSELECTION = 2572;
        #endregion

        #region "CodeIndent Handlers"
        const int SCI_SETLINEINDENTATION = 2126;
        const int SCI_GETLINEINDENTATION = 2127;

        private void SetIndent(int line, int indent)
        {
            DirectMessage(SCI_SETLINEINDENTATION, new IntPtr(line), new IntPtr(indent));
        }

        private int GetIndent(int line)
        {
            return (DirectMessage(SCI_GETLINEINDENTATION, new IntPtr(line), IntPtr.Zero).ToInt32());
        }
        #endregion
    }
}
