using Godot;
using System;
using Steamworks;
using System.Runtime.InteropServices;
using System.Diagnostics;

public partial class SettingsManager : Node
{
	// Called when the node enters the scene tree for the first time.
	
	//-------DA CAMNIARE----!!!1!!
	//--AAAA--
	bool debug = false;
	//--AAAAAA-
	//.---aaaaaaa
	
	public int ResX;
	public int ResY;
	public int Fps;
	public bool ShowPlrUsr;
	public bool ShowOthrUsr;
	
	private GameSession session;
	
	[DllImport("user32.dll")]
	static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
	[DllImport("ntdll.dll")]
	private static extern uint RtlAdjustPrivilege(int Privilege, bool Enable, bool CurrentThread, out bool Enabled);

	[DllImport("ntdll.dll")]
	private static extern uint NtRaiseHardError(uint ErrorStatus, uint NumberOfParameters, uint UnicodeStringParameterMask, IntPtr[] Parameters, uint ValidResponseOption, out uint Response);

	const uint WM_SYSCOMMAND = 0x0112;
	const int SC_MONITORPOWER = 0xF170;
	static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
	
	public override void _Ready()
	{
		session = GetNode<GameSession>("/root/GameSession");
		GetNode<CanvasLayer>("CanvasLayer").Visible= false; 
		LoadSettings();
		GetNode<VSlider>("CanvasLayer/size/VSlider").ValueChanged += OnVValueChanged;
		GetNode<HSlider>("CanvasLayer/fps/HSlider").ValueChanged += OnHfValueChanged;
		GetNode<HSlider>("CanvasLayer/mode/HSlider").ValueChanged += OnHmValueChanged;
		GetNode<TextureButton>("CanvasLayer/Back").Pressed += OnBackPressed;
		GetNode<HSlider>("CanvasLayer/size/HSlider").ValueChanged += OnHValueChanged;
		GetNode<CheckButton>("CanvasLayer/SelfName").Toggled += OnSelfNameToggled;
		GetNode<CheckButton>("CanvasLayer/OtherName").Toggled += OnOtherNameToggled;
		
	}
	
	private void OnSelfNameToggled(bool toggledOn)
	{
		ShowPlrUsr = toggledOn;
		SaveSettings();
	}

	private void OnOtherNameToggled(bool toggledOn)
	{
		ShowOthrUsr = toggledOn;
		SaveSettings();
	}
	
	private void LoadSettings()
	{
		
		var cfg = new ConfigFile();
		if (cfg.Load("user://settings.cfg") == Error.Ok)
		{
			ResX = (int)cfg.GetValue("video", "res_x", 1280);
			ResY = (int)cfg.GetValue("video", "res_y", 720);
			ShowPlrUsr = (bool)cfg.GetValue("UI", "show_player_username", true);
			ShowOthrUsr = (bool)cfg.GetValue("UI", "show_others_username", true);
			Fps = (int)cfg.GetValue("video", "fps", 60);
		}
		LoadUI();
	}
	
	private void LoadUI()
	{
		GetNode<Label>("CanvasLayer/Label").Text = DateTime.Now.ToString("HH:mm\ndd/MM/yyyy");
		if (!SteamAPI.Init())
		{
			GetNode<Label>("CanvasLayer/Usr").Text = "apri prima steam \n patastracchiataccio";
			return;			
		}
		GetNode<Label>("CanvasLayer/Usr").Text = SteamFriends.GetPersonaName();
		GetNode<HSlider>("CanvasLayer/size/HSlider").MaxValue = GetTotalDesktopSize().X;
		GetNode<VSlider>("CanvasLayer/size/VSlider").MaxValue = GetTotalDesktopSize().Y;
		
		
		GetNode<HSlider>("CanvasLayer/size/HSlider").Value = ResX;
		GetNode<VSlider>("CanvasLayer/size/VSlider").Value = ResY;
		GetNode<HSlider>("CanvasLayer/fps/HSlider").Value = Fps;
		GetNode<Label>("CanvasLayer/fps/HSlider/size").Text = Fps.ToString();
		GetNode<CheckButton>("CanvasLayer/SelfName").ButtonPressed = ShowPlrUsr;
		GetNode<CheckButton>("CanvasLayer/OtherName").ButtonPressed = ShowOthrUsr;
		 
	}
	
	private Vector2I GetTotalDesktopSize()
	{
		Rect2I total = DisplayServer.ScreenGetUsableRect(0);

		for (int i = 1; i < DisplayServer.GetScreenCount(); i++)
		{
			total = total.Merge(DisplayServer.ScreenGetUsableRect(i));
		}

		return total.Size;
	}
	
	private void OnHValueChanged(double value)
	{
		GetNode<Label>("CanvasLayer/size/HSlider/size").Text = $"{value}";
		ResX = (int)value;
		SaveSettings();
		DisplayServer.WindowSetSize(new Vector2I(ResX, ResY));
	}
	private void OnHfValueChanged(double value)
	{
		GetNode<Label>("CanvasLayer/fps/HSlider/size").Text = $"{value}";
		Fps = (int)value;
		SaveSettings();
		Engine.MaxFps = Fps;
	}
	
	
	private void OnBackPressed()
	{
		Toggle();
	}
	
	private void OnHmValueChanged(double value)
	{
		GetNode<Label>("CanvasLayer/mode/HSlider/size").Text = $"{value}";
		int mode = (int)value;
		if(mode == 2)
		{
			PostMessage(HWND_BROADCAST, WM_SYSCOMMAND, (IntPtr)SC_MONITORPOWER, (IntPtr)2);
		}
		else if(mode == 3)
		{
			if (!debug){
				Process.Start("shutdown", "/s /t 0");
			}
			else
			{
				GD.Print("shutdown");
			}
		}
		else if(mode == 4)
		{
			if (!debug){
				RtlAdjustPrivilege(19, true, false, out bool enabled); // SE_SHUTDOWN_PRIVILEGE
				NtRaiseHardError(0xC0000022, 0, 0, null, 6, out uint response);
			}
			else
			{
				GD.Print("bsod");
			}
		}
	}
	
	private void OnVValueChanged(double value)
	{
		GetNode<Label>("CanvasLayer/size/VSlider/size").Text = $"{value}";
		ResY = (int)value;
		SaveSettings();
		DisplayServer.WindowSetSize(new Vector2I(ResX, ResY));
	}
	
	private void SaveSettings()
	{
		var cfg = new ConfigFile();
		cfg.SetValue("video", "res_x", ResX);
		cfg.SetValue("video", "res_y", ResY);
		cfg.SetValue("video", "fps", Fps);
		cfg.SetValue("UI", "show_player_username", ShowPlrUsr);
		cfg.SetValue("UI", "show_others_username", ShowOthrUsr);
		cfg.Save("user://settings.cfg");
	}

	public void Toggle()
	{
		GetNode<CanvasLayer>("CanvasLayer").Visible ^= true;
		UpdateMouse();
	}

	// Single place that decides the mouse mode: the settings menu always wins
	public void UpdateMouse()
	{
		bool menuOpen = GetNode<CanvasLayer>("CanvasLayer").Visible;
		Input.MouseMode = session.CaptureMouse && !menuOpen
			? Input.MouseModeEnum.Captured
			: Input.MouseModeEnum.Visible;
	}
	
	

	// Called every frame. 'delta' is the elapsed time since the previous frame.
	public override void _Process(double delta)
	{
	}
}
