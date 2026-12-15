using System;
using System.Collections.Generic;
using System.Diagnostics;
using Sandbox;
using Sandbox.UI;

namespace GtaV;

internal sealed class WorldStreamingPanel : Panel
{
	internal enum Tab { Overview, Render, Collision, Props, Interiors, Navigation, Vehicles, Ladders, Water, Reflections }

	static readonly Color Surface = new( 0.045f, 0.07f, 0.11f, 0.90f );
	static readonly Color Accent = new( 0.12f, 0.32f, 0.45f );
	static readonly Color Inactive = new( 0.12f, 0.17f, 0.24f );
	readonly Button[] tabs;
	readonly Panel rows;
	readonly List<(Label Name, Label Value)> labels = new();

	internal Tab Selected { get; private set; }
	double nextRefresh;
	double frameSum, streamSum, framePeak, streamPeak;
	int samples;
	bool interactive;

	internal WorldStreamingPanel()
	{
		Style.Position = PositionMode.Absolute;
		Style.Left = 16;
		Style.Top = 16;
		Style.Width = 470;
		Style.MaxWidth = Length.Percent( 94 );
		Style.FlexDirection = FlexDirection.Column;
		Style.Padding = 12;
		Style.Set( "border-radius", "8px" );
		Style.BackgroundColor = Surface;
		Style.FontFamily = "Roboto Mono";
		Style.FontSize = 14;
		Style.FontColor = new Color( 0.9f, 0.94f, 0.98f );
		Style.PointerEvents = PointerEvents.None;

		var title = AddChild( new Label( "GTA World Streaming" ) );
		title.Style.FontSize = 18;
		title.Style.MarginBottom = 8;

		var strip = AddChild<Panel>();
		strip.Style.FlexWrap = Wrap.Wrap;
		strip.Style.MarginBottom = 8;
		var values = Enum.GetValues<Tab>();
		tabs = new Button[values.Length];
		foreach ( var tab in values )
		{
			var button = strip.AddChild( new Button( tab.ToString(), () => Select( tab ) ) );
			button.Style.PointerEvents = PointerEvents.None;
			button.Style.MarginRight = 4;
			button.Style.MarginBottom = 4;
			button.Style.PaddingLeft = button.Style.PaddingRight = 8;
			button.Style.PaddingTop = button.Style.PaddingBottom = 4;
			button.Style.Set( "border-radius", "4px" );
			button.Style.BackgroundColor = Inactive;
			tabs[(int)tab] = button;
		}

		rows = AddChild<Panel>();
		rows.Style.FlexDirection = FlexDirection.Column;
		Select( Tab.Overview );
	}

	internal void SetInteractive( bool enabled )
	{
		if ( interactive == enabled ) return;
		interactive = enabled;
		foreach ( var button in tabs )
			button.Style.PointerEvents = enabled ? PointerEvents.All : PointerEvents.None;
	}

	void Select( Tab tab )
	{
		tabs[(int)Selected].Style.BackgroundColor = Inactive;
		Selected = tab;
		tabs[(int)Selected].Style.BackgroundColor = Accent;
		nextRefresh = 0;
	}

	internal void Sample( long started )
	{
		double frame = RealTime.Delta * 1000;
		double stream = Stopwatch.GetElapsedTime( started ).TotalMilliseconds;
		frameSum += frame;
		streamSum += stream;
		framePeak = Math.Max( framePeak, frame );
		streamPeak = Math.Max( streamPeak, stream );
		samples++;
	}

	internal bool RefreshDue => RealTime.NowDouble >= nextRefresh;

	internal string FrameTime => FormatTime( frameSum, framePeak );
	internal string StreamTime => FormatTime( streamSum, streamPeak );

	string FormatTime( double sum, double peak ) => samples == 0 ? "—" : $"{sum / samples:F2} / {peak:F2} ms";

	internal void Show( (string Name, string Value)[] data )
	{
		nextRefresh = RealTime.NowDouble + 0.25;
		frameSum = streamSum = framePeak = streamPeak = 0;
		samples = 0;
		for ( int i = 0; i < data.Length; i++ )
		{
			if ( i == labels.Count )
			{
				var row = rows.AddChild<Panel>();
				row.Style.JustifyContent = Justify.SpaceBetween;
				row.Style.PaddingTop = row.Style.PaddingBottom = 3;
				labels.Add( (row.AddChild( new Label() ), row.AddChild( new Label() )) );
			}
			var (name, value) = labels[i];
			name.Parent.Style.Display = DisplayMode.Flex;
			name.Text = data[i].Name;
			value.Text = data[i].Value;
		}
		for ( int i = data.Length; i < labels.Count; i++ )
			labels[i].Name.Parent.Style.Display = DisplayMode.None;
	}
}
