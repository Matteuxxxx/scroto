using Godot;

public partial class GameSession : Node
{
	public string[] ModelPaths = { "", "", "" };
	public float[] ModelScales = { 1f, 1f, 1f };
	public float[] YRots = { 0f, 0f, 0f };
	public float Norm = 1f;
	public bool IsHost = false;
	public bool InGame = false;
	public bool CaptureMouse = false; // true while the mouse controls something in game
}
