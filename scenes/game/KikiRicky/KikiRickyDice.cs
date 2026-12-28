using Godot;
using Steamworks;
using System.Collections.Generic;

// Dice roll animation: two vertical reels that stop on the values already rolled
public partial class KikiRicky
{
	private const int FaceSize = 200;                // pixels
	private const float SpinTime = 2.5f;             // first reel, the second stops later
	private const float SpinExtra = 1f;
	private const float ShowTime = 1f;               // result stays on screen
	// second dice, faces 4-5-6: change the order here to change which photo is doubled
	private static readonly string[] PhotoFaces = { "KR_1", "KR_1", "KR_2" };

	private CanvasLayer _diceUi;

	// Jollies: rolled with a 6, they stay in the corners between turns
	private const float JollyScale = 0.4f;           // size once in its corner
	private const float JollyMargin = 20f;
	private const float JollyStack = 30f;            // shift when a corner is already taken
	private CanvasLayer _jollyUi;
	private readonly int[] _cornerCount = new int[4];
	private readonly List<TextureRect> _jollies = new(); // Count = jollies I own

	private async void ShowDice()
	{
		CloseDice();
		int turn = _turn;
		var ui = _diceUi = new CanvasLayer();
		AddChild(ui);

		var center = new CenterContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
		center.SetAnchorsPreset(Control.LayoutPreset.FullRect);
		ui.AddChild(center);
		var row = new HBoxContainer();
		row.AddThemeConstantOverride("separation", 40);
		center.AddChild(row);

		// faces in dice order: the 3 models, then the 3 photos
		var models = new List<Texture2D>();
		for (int slot = 0; slot < 3; slot++) models.Add(ModelPreview(ui, slot));
		var all = new List<Texture2D>(models);
		foreach (string name in PhotoFaces) all.Add(LoadPhoto(name));

		SpinReel(row, models, Dice1 - 1, SpinTime);
		SpinReel(row, all, Dice2 - 1, SpinTime + SpinExtra);
		if (Dice2 == 6) AwardJolly(all[5], SpinTime + SpinExtra);

		await ToSignal(GetTree().CreateTimer(SpinTime + SpinExtra + ShowTime), SceneTreeTimer.SignalName.Timeout);
		if (!IsInstanceValid(this) || turn != _turn || ui != _diceUi) return; // turn ended meanwhile
		CloseDice();
		_nextMove = true;
	}

	private void CloseDice()
	{
		if (IsInstanceValid(_diceUi)) _diceUi.QueueFree();
		_diceUi = null;
	}

	// Waits for the reel to stop, grows on top of it, then flies to a corner
	private void AwardJolly(Texture2D picture, float reelTime)
	{
		if (_jollyUi == null) AddChild(_jollyUi = new CanvasLayer { Layer = 2 }); // above the dice

		// random corner among the least used ones: 0 = top left, 1 = top right, 2 = bottom left, 3 = bottom right
		int least = Mathf.Min(Mathf.Min(_cornerCount[0], _cornerCount[1]), Mathf.Min(_cornerCount[2], _cornerCount[3]));
		var free = new List<int>();
		for (int i = 0; i < 4; i++)
			if (_cornerCount[i] == least) free.Add(i);
		int corner = free[System.Random.Shared.Next(free.Count)];
		int below = _cornerCount[corner]++;

		Vector2 screen = GetViewport().GetVisibleRect().Size;
		Vector2 half = Vector2.One * FaceSize / 2f;
		bool right = corner % 2 == 1, bottom = corner >= 2;

		// centers: over the second reel at first, in the corner at the end
		Vector2 start = screen / 2f + new Vector2(FaceSize / 2f + 20f, 0); // 20 = half the reels separation
		float inset = JollyMargin + FaceSize * JollyScale / 2f;
		var end = new Vector2(right ? screen.X - inset : inset, bottom ? screen.Y - inset : inset);
		end.X += (right ? -1 : 1) * below * JollyStack;

		var icon = new TextureRect
		{
			Texture = picture,
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
			Size = half * 2,
			PivotOffset = half,                        // scales around its center
			Position = start - half,
			Visible = false,
			MouseFilter = Control.MouseFilterEnum.Ignore
		};
		_jollyUi.AddChild(icon);
		_jollies.Add(icon);

		var tween = icon.CreateTween();
		tween.TweenInterval(reelTime + 0.3f);          // tiny pause after the reel stops
		tween.TweenCallback(Callable.From(icon.Show));
		tween.TweenProperty(icon, "scale", Vector2.One * 1.4f, 0.3f)
			.SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
		tween.TweenInterval(0.2f);
		tween.TweenProperty(icon, "position", end - half, 0.6f)
			.SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.InOut);
		tween.Parallel().TweenProperty(icon, "scale", Vector2.One * JollyScale, 0.6f)
			.SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.InOut);
	}

	// A window that shows one face (and a bit of its neighbours) over a long strip of faces
	private static void SpinReel(Container parent, List<Texture2D> faces, int result, float time)
	{
		const int loops = 4;
		float height = FaceSize * 1.6f;
		float middle = (height - FaceSize) / 2f;

		var window = new Panel { CustomMinimumSize = new Vector2(FaceSize, height), ClipContents = true };
		parent.AddChild(window);
		// random order every roll, then find where the rolled face ended up
		var order = new int[faces.Count];
		for (int i = 0; i < order.Length; i++) order[i] = i;
		System.Random.Shared.Shuffle(order);

		var strip = new Control();
		window.AddChild(strip);

		for (int i = 0; i < faces.Count * (loops + 2); i++)
			strip.AddChild(new TextureRect
			{
				Texture = faces[order[i % faces.Count]],
				ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
				StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
				Position = new Vector2(0, i * FaceSize),
				Size = new Vector2(FaceSize, FaceSize)
			});

		int stop = faces.Count * loops + System.Array.IndexOf(order, result);
		strip.Position = new Vector2(0, middle - faces.Count * FaceSize);
		strip.CreateTween()
			.TweenProperty(strip, "position:y", middle - stop * FaceSize, time)
			.SetTrans(Tween.TransitionType.Cubic)
			.SetEase(Tween.EaseType.Out);
	}

	// Renders one of my models in its own little world, and returns it as a picture
	private Texture2D ModelPreview(Node parent, int slot)
	{
		var view = new SubViewport
		{
			Size = new Vector2I(FaceSize, FaceSize),
			OwnWorld3D = true,
			TransparentBg = true,
			RenderTargetUpdateMode = SubViewport.UpdateMode.Always
		};
		parent.AddChild(view);

		var camera = new Camera3D
		{
			Projection = Camera3D.ProjectionType.Orthogonal,
			Size = 1.4f,
			Environment = new Godot.Environment
			{
				AmbientLightSource = Godot.Environment.AmbientSource.Color,
				AmbientLightColor = Colors.White,
				AmbientLightEnergy = 0.5f
			}
		};
		view.AddChild(camera);
		camera.LookAtFromPosition(new Vector3(0, 0.4f, 2), Vector3.Zero);
		view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-40, 30, 0) });

		ulong me = SteamUser.GetSteamID().m_SteamID;
		var model = ModelUtils.Load(_steam.GetModel(me, slot, out _, out float yrot));
		if (model == null) return view.GetTexture();
		Aabb box = ModelUtils.Bounds(model);
		var basis = new Basis(Vector3.Up, yrot) * Basis.FromScale(Vector3.One / box.GetLongestAxisSize());
		model.Transform = new Transform3D(basis, -(basis * box.GetCenter()));
		view.AddChild(model);
		return view.GetTexture();
	}

	private static Texture2D LoadPhoto(string name)
	{
		foreach (string ext in new[] { "png", "jpg", "jpeg", "webp" })
		{
			string path = $"res://data/textures/{name}.{ext}";
			if (ResourceLoader.Exists(path)) return GD.Load<Texture2D>(path);
		}
		GD.PrintErr($"photo {name} not found in data/textures");
		return new PlaceholderTexture2D { Size = new Vector2(FaceSize, FaceSize) };
	}
}
