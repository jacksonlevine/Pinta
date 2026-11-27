//
// MoveSelectedTool.cs
//
// Author:
//       Jonathan Pobst <monkey@jpobst.com>
//
// Copyright (c) 2010 Jonathan Pobst
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.

using System;
using System.Linq;
using Cairo;
using Pinta.Core;

namespace Pinta.Tools;

public sealed class MoveSelectedTool : BaseTransformTool
{
	private const Filter DEFAULT_RESAMPLING_FILTER = Filter.Good;

	private MovePixelsHistoryItem? hist;
	private DocumentSelection? original_selection;
	private readonly Matrix original_transform = CairoExtensions.CreateIdentityMatrix ();

	private readonly SystemManager system_manager;
	private readonly IWorkspaceService workspace;
	private ToolBarDropDownButton? resampling_drop_down;
	private int preferred_resampling_index;
	private Document? active_document;

	public MoveSelectedTool (IServiceProvider services) : base (services)
	{
		system_manager = services.GetService<SystemManager> ();
		workspace = services.GetService<IWorkspaceService> ();
		workspace.ActiveDocumentChanged += (_, _) => {
			if (IsActiveTool ()) {
				TrackDocument (workspace.HasOpenDocuments ? workspace.ActiveDocument : null);
				RefreshResamplingDropDown (this, EventArgs.Empty);
			}
		};
	}

	public override string Name => Translations.GetString ("Move Selected Pixels");
	public override string Icon => Pinta.Resources.Icons.ToolMove;
	// Translators: {0} is 'Ctrl', or a platform-specific key such as 'Command' on macOS.
	public override string StatusBarText => Translations.GetString (
		"Left click and drag the selection to move selected content." +
		"\nHold {0} to scale instead of move." +
		"\nRight click and drag the selection to rotate selected content." +
		"\nHold Shift to rotate in steps." +
		"\nUse arrow keys to move selected content by a single pixel.",
		system_manager.CtrlLabel ());

	public override Gdk.Cursor DefaultCursor => Gdk.Cursor.NewFromTexture (Resources.GetIcon (Pinta.Resources.Icons.ToolMoveCursor), 0, 0, null);
	public override Gdk.Key ShortcutKey => new (Gdk.Constants.KEY_M);
	public override int Priority => 5;

	private ToolBarDropDownButton ResamplingDropDown {
		get {
			if (resampling_drop_down is null) {
				resampling_drop_down = ToolBarDropDownButton.New (showLabel: true);
				// Translators: Good is Cairo's adaptive resampling filter.
				resampling_drop_down.AddItem (Translations.GetString ("Good (Adaptive)"), string.Empty, DEFAULT_RESAMPLING_FILTER);
				foreach (ResamplingMode mode in Enum.GetValues<ResamplingMode> ())
					resampling_drop_down.AddItem (mode.GetLabel (), string.Empty, mode.ToCairoFilter ());
				resampling_drop_down.SelectedIndex = Settings.GetSetting (SettingNames.MOVE_SELECTED_RESAMPLING, 0);
				preferred_resampling_index = resampling_drop_down.SelectedIndex;
				resampling_drop_down.SelectedItemChanged += OnResamplingChanged;
			}

			return resampling_drop_down;
		}
	}

	protected override void OnBuildToolBar (Gtk.Box toolbar)
	{
		base.OnBuildToolBar (toolbar);
		toolbar.Append (Gtk.Label.New (Translations.GetString ("Resampling:")));
		toolbar.Append (ResamplingDropDown);
	}

	protected override void OnSaveSettings (ISettingsService settings)
	{
		base.OnSaveSettings (settings);
		if (resampling_drop_down is not null)
			settings.PutSetting (SettingNames.MOVE_SELECTED_RESAMPLING, preferred_resampling_index);
	}

	private void OnResamplingChanged (object? sender, EventArgs e)
	{
		preferred_resampling_index = ResamplingDropDown.SelectedIndex;
		if (active_document?.Layers.ShowSelectionLayer != true)
			return;

		active_document.Layers.SelectionLayer.TransformFilter = ResamplingDropDown.SelectedItem.GetTagOrDefault (DEFAULT_RESAMPLING_FILTER);
		active_document.Workspace.Invalidate ();
	}

	private void RefreshResamplingDropDown (object? sender, EventArgs e)
	{
		ToolBarDropDownButton drop_down = ResamplingDropDown;
		Filter? filter = active_document?.Layers.ShowSelectionLayer == true
			? active_document.Layers.SelectionLayer.TransformFilter
			: null;
		ToolBarItem? item = filter is Filter value
			? drop_down.Items.FirstOrDefault (item => item.Tag is Filter tag && tag == value)
			: null;

		drop_down.SelectedItemChanged -= OnResamplingChanged;
		drop_down.SelectedItem = item ?? drop_down.Items[preferred_resampling_index];
		drop_down.SelectedItemChanged += OnResamplingChanged;
	}

	private void TrackDocument (Document? document)
	{
		if (active_document is not null) {
			active_document.History.HistoryItemAdded -= RefreshResamplingDropDown;
			active_document.History.ActionUndone -= RefreshResamplingDropDown;
			active_document.History.ActionRedone -= RefreshResamplingDropDown;
		}

		active_document = document;
		if (document is not null) {
			document.History.HistoryItemAdded += RefreshResamplingDropDown;
			document.History.ActionUndone += RefreshResamplingDropDown;
			document.History.ActionRedone += RefreshResamplingDropDown;
		}
	}

	protected override void OnActivated (Document? document)
	{
		base.OnActivated (document);
		TrackDocument (document);
		RefreshResamplingDropDown (this, EventArgs.Empty);
	}

	protected override RectangleD GetSourceRectangle (Document document)
		=> document.Selection.GetBounds ();

	protected override void OnStartTransform (Document document)
	{
		base.OnStartTransform (document);

		// If there is no selection, select the whole image.
		if (document.Selection.SelectionPolygons.Count == 0) {
			RectangleD imageBounds = new (0, 0, document.ImageSize.Width, document.ImageSize.Height);
			document.Selection.CreateRectangleSelection (imageBounds);
		}

		original_selection = document.Selection.Clone ();
		original_transform.InitMatrix (document.Layers.SelectionLayer.Transform);

		hist = new MovePixelsHistoryItem (Icon, Name, document);
		hist.TakeSnapshot (!document.Layers.ShowSelectionLayer);

		if (!document.Layers.ShowSelectionLayer) {
			// Copy the selection to the temp layer
			document.Layers.CreateSelectionLayer ();
			document.Layers.ShowSelectionLayer = true;
			// Use same BlendMode, Opacity and Visibility for SelectionLayer
			document.Layers.SelectionLayer.BlendMode = document.Layers.CurrentUserLayer.BlendMode;
			document.Layers.SelectionLayer.Opacity = document.Layers.CurrentUserLayer.Opacity;
			document.Layers.SelectionLayer.Hidden = document.Layers.CurrentUserLayer.Hidden;

			using Context selection_ctx = new (document.Layers.SelectionLayer.Surface);
			selection_ctx.AppendPath (document.Selection.SelectionPath);
			selection_ctx.FillRule = FillRule.EvenOdd;
			selection_ctx.SetSourceSurface (document.Layers.CurrentUserLayer.Surface, 0, 0);
			selection_ctx.Clip ();
			selection_ctx.Paint ();

			var surf = document.Layers.CurrentUserLayer.Surface;

			using Context surf_ctx = new (surf);
			surf_ctx.AppendPath (document.Selection.SelectionPath);
			surf_ctx.FillRule = FillRule.EvenOdd;
			surf_ctx.Operator = Cairo.Operator.Clear;
			surf_ctx.Fill ();
		}

		document.Layers.SelectionLayer.TransformFilter = ResamplingDropDown.SelectedItem.GetTagOrDefault (DEFAULT_RESAMPLING_FILTER);
		document.Workspace.Invalidate ();
	}

	protected override void OnUpdateTransform (Document document, Matrix transform)
	{
		base.OnUpdateTransform (document, transform);

		document.Selection = original_selection!.Transform (transform); // NRT - Set in OnStartTransform
		document.Selection.Visible = true;

		document.Layers.SelectionLayer.Transform.InitMatrix (original_transform);
		document.Layers.SelectionLayer.Transform.Multiply (transform);

		document.Workspace.Invalidate ();
	}

	protected override void OnFinishTransform (Document document, Matrix transform)
	{
		base.OnFinishTransform (document, transform);

		// Also transform the base selection used for the various select modes.
		var prev_selection = document.PreviousSelection;
		document.PreviousSelection = prev_selection.Transform (transform);

		if (hist != null)
			document.History.PushNewItem (hist);

		hist = null;
		original_selection = null;
		original_transform.InitIdentity ();
	}

	protected override void OnCommit (Document? document)
	{
		document?.FinishSelection ();
	}

	protected override void OnDeactivated (Document? document, BaseTool? newTool)
	{
		base.OnDeactivated (document, newTool);

		document?.FinishSelection ();
		TrackDocument (null);
	}
}
