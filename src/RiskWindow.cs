using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Hd2Qd.HD2Music;

/// <summary>Kugou risk challenge dialog: SMS code (v_type 32) or a code string copied
/// from the browser captcha page (v_type 23). Reads UiState only; closing drops the retry.</summary>
public sealed class RiskWindow : Window
{
	readonly Engine _engine;
	readonly DispatcherTimer _timer;
	TextBlock _message;
	TextBox _input;
	Button _submit;
	Button _openPage;
	Button _cancel;
	string _appliedLang = "";
	bool _closing;

	public RiskWindow(Engine engine)
	{
		_engine = engine;
		Title = I18n.Text("安全验证");
		Width = 400.0;
		SizeToContent = SizeToContent.Height;
		ResizeMode = ResizeMode.NoResize;
		WindowStartupLocation = WindowStartupLocation.CenterOwner;
		Background = Theme.Ground900;
		Foreground = Theme.Ink;
		FontFamily = Theme.Font("Ui");
		FontSize = 13.0;

		var root = new StackPanel { Margin = new Thickness(20.0, 18.0, 20.0, 18.0) };
		_message = new TextBlock
		{
			Text = "正在获取酷狗验证信息…",
			FontSize = 12.0,
			Foreground = Theme.Ink,
			TextWrapping = TextWrapping.Wrap,
			Margin = new Thickness(0.0, 0.0, 0.0, 10.0)
		};
		root.Children.Add(_message);
		_input = new TextBox
		{
			Style = Theme.S("Input"),
			Height = 38.0,
			Tag = "验证码",
			Margin = new Thickness(0.0, 0.0, 0.0, 10.0)
		};
		root.Children.Add(_input);
		var row = new StackPanel { Orientation = Orientation.Horizontal };
		_submit = SmallRiskButton("提交验证", delegate { _engine.KugouRiskSubmit(_input.Text); });
		row.Children.Add(_submit);
		_openPage = SmallRiskButton("重新打开验证页", delegate { _engine.OpenKugouRiskPage(); });
		row.Children.Add(_openPage);
		_cancel = SmallRiskButton("取消", delegate { _engine.KugouRiskCancel(); });
		row.Children.Add(_cancel);
		root.Children.Add(row);
		Content = root;
		I18n.Apply(this);

		_timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400.0) };
		_timer.Tick += delegate { Update(); };
		Loaded += delegate
		{
			_timer.Start();
			Update();
		};
		Closed += delegate
		{
			_timer.Stop();
			_engine.KugouRiskCancel();
		};
	}

	static Button SmallRiskButton(string text, Action action)
	{
		Button button = new Button
		{
			Content = text,
			Style = Theme.S("Ghost"),
			Height = 32.0,
			MinHeight = 32.0,
			Padding = new Thickness(14.0, 0.0, 14.0, 0.0),
			FontSize = 11.0,
			Margin = new Thickness(0.0, 0.0, 8.0, 0.0)
		};
		button.Click += delegate
		{
			try
			{
				action();
			}
			catch (Exception e)
			{
				Util.Log("risk action: " + e.Message);
			}
		};
		return button;
	}

	void Update()
	{
		string lang = I18n.CurrentLang;
		if (!string.Equals(lang, _appliedLang, StringComparison.Ordinal))
		{
			I18n.Apply(this);
			// Window.Title is not part of the tree Apply walks
			Title = I18n.Text("安全验证");
			_appliedLang = lang;
		}
		if (_closing)
		{
			return;
		}
		UiState state = _engine.Snapshot();
		if (string.IsNullOrEmpty(state.KugouRiskEventId))
		{
			_closing = true;
			Close();
			return;
		}
		_message.Text = I18n.Text(string.IsNullOrEmpty(state.KugouRiskNotice) ? "正在获取酷狗验证信息…" : state.KugouRiskNotice);
		bool needsInput = state.KugouRiskStage == "need_code" || state.KugouRiskStage == "need_captcha" || state.KugouRiskStage == "failed";
		_input.Visibility = needsInput ? Visibility.Visible : Visibility.Collapsed;
		_submit.Visibility = needsInput ? Visibility.Visible : Visibility.Collapsed;
		_submit.IsEnabled = state.KugouRiskStage != "verifying";
		_openPage.Visibility = state.KugouRiskType == 23 ? Visibility.Visible : Visibility.Collapsed;
	}
}
