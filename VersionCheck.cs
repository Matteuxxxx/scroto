using Godot;
using System;

public partial class VersionCheck : Node
{
	private const string CurrentVersion = "1.0.0";
	private HttpRequest _http;

	public override void _Ready()
	{
		_http = new HttpRequest();
		AddChild(_http);
		_http.RequestCompleted += OnVersionChecked;
		//_http.Request("https://api.github.com/repos/USER/REPO/releases/latest",
		//	new[] { "User-Agent: godot-game" });   // GitHub rejects requests without a User-Agent
	}

	private void OnVersionChecked(long result, long code, string[] headers, byte[] body)
	{
		if (code != 200) return;
		var json = Json.ParseString(body.GetStringFromUtf8()).AsGodotDictionary();
		string latest = json["tag_name"].AsString().TrimStart('v');
		if (latest != CurrentVersion)
			GD.Print("Update available: " + latest);
		// the zip URL is in json["assets"][0]["browser_download_url"]
	}
}
