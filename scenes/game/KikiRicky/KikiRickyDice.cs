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
