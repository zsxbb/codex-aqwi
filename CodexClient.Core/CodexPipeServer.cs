using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using Pixelplacement;
using UnityEngine;

public class CodexPipeServer : MonoBehaviour
{
	private string pipeName;
	private Thread serverThread;
	private volatile bool running;
	private NamedPipeServerStream currentPipe;
	private StreamWriter currentWriter;
	private readonly object writeLock = new object();
	private float stateTimer;

	private void Awake()
	{
		pipeName = Environment.GetEnvironmentVariable("CODEX_PIPE");
		if (string.IsNullOrEmpty(pipeName))
		{
			Destroy(this);
			return;
		}

		running = true;
		serverThread = new Thread(ServerLoop)
		{
			IsBackground = true,
			Name = "CodexPipeServer"
		};
		serverThread.Start();
		Debug.Log("[CodexPipe] Listening on pipe: " + pipeName);
	}

	private void Update()
	{
		if (!running) return;
		stateTimer += Time.unscaledDeltaTime;
		if (stateTimer >= 0.45f)
		{
			stateTimer = 0f;
			SendStateSnapshot();
		}
	}

	private void OnDestroy()
	{
		running = false;
		try
		{
			currentPipe?.Dispose();
		}
		catch { }
	}

	private void ServerLoop()
	{
		while (running)
		{
			try
			{
				using (var pipe = new NamedPipeServerStream(
					pipeName,
					PipeDirection.InOut,
					1,
					PipeTransmissionMode.Byte,
					PipeOptions.Asynchronous))
				{
					currentPipe = pipe;
					pipe.WaitForConnection();
					if (!running) break;

					using (var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true))
					using (var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, true) { AutoFlush = true })
					{
						lock (writeLock)
						{
							currentWriter = writer;
						}

						Loom.QueueOnMainThread(SendStateSnapshot);

						while (running && pipe.IsConnected)
						{
							string line = reader.ReadLine();
							if (line == null) break;
							if (line.Length == 0) continue;
							HandleCommand(line);
						}
					}
				}
			}
			catch (IOException)
			{
				// Client disconnected cleanly
			}
			catch (ObjectDisposedException)
			{
				break;
			}
			catch (Exception ex)
			{
				Debug.LogWarning("[CodexPipe] Error: " + ex.Message);
				Thread.Sleep(300);
			}
			finally
			{
				lock (writeLock)
				{
					currentWriter = null;
				}
				currentPipe = null;
			}
		}
	}

	private void HandleCommand(string line)
	{
		// Simple tab-delimited protocol: cmd\tkey\tvalue
		// Avoids pulling external JSON dependencies into Unity's netstandard2.1 runtime.
		string[] parts = line.Split('\t');
		if (parts.Length == 0) return;
		string cmd = parts[0];
		string key = parts.Length > 1 ? parts[1] : "";
		string value = parts.Length > 2 ? parts[2] : "";

		Loom.QueueOnMainThread(() =>
		{
			var trainer = CodexClientCore.Instance;
			if (trainer == null) return;

			switch (cmd)
			{
				case "getState":
					SendStateSnapshot();
					break;

				case "toggleMenu":
					trainer.ToggleMenu();
					SendStateSnapshot();
					break;

				case "set":
					ApplySetting(trainer, key, value);
					SendStateSnapshot();
					break;

				case "action":
					ExecuteAction(trainer, key);
					SendStateSnapshot();
					break;

				case "voice":
					ExecuteVoice(key, value);
					SendStateSnapshot();
					break;
			}
		});
	}

	private static bool ParseBool(string value)
	{
		return value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase);
	}

	private static void ApplySetting(CodexClientCore t, string key, string value)
	{
		switch (key)
		{
			case "isEnabled": t.isEnabled = ParseBool(value); break;
			case "autoTarget": t.autoTarget = ParseBool(value); break;
			case "targetByName": t.targetByName = ParseBool(value); break;
			case "targetSearchNames": t.targetSearchNames = value; break;
			case "autoAttackSlot0": t.autoAttackSlot0 = ParseBool(value); break;
			case "autoSkills": t.autoSkills = ParseBool(value); break;
			case "autoMove": t.autoMove = ParseBool(value); break;
			case "smartEvade": t.smartEvade = ParseBool(value); break;
			case "infiniteRange": t.infiniteRange = ParseBool(value); break;
			case "keepCellOnDeath": t.keepCellOnDeath = ParseBool(value); break;
			case "noclip": t.noclip = ParseBool(value); break;
			case "autoLoot": t.autoLoot = ParseBool(value); break;
			case "lootSearchNames": t.lootSearchNames = value; break;
			case "lootMode":
				if (Enum.TryParse(value, true, out CodexClientCore.LootMode mode))
					t.lootMode = mode;
				break;
			case "maidEnabled": t.maidEnabled = ParseBool(value); break;
			case "maidActive": t.maidActive = ParseBool(value); break;
			case "maidTargetUsername": t.maidTargetUsername = value; break;
			case "showMenu": t.showMenu = ParseBool(value); break;
		}
	}

	private static void ExecuteAction(CodexClientCore t, string action)
	{
		switch (action)
		{
			case "resetAll":
				t.ResetAll();
				break;
			case "clearTarget":
				if (Entity.mainPlayer != null) Entity.mainPlayer.target = null;
				break;
			case "cancelBattle":
				t.CancelBattle();
				break;
			case "mapInfo":
				if (Area.currentArea != null && Entity.mainPlayer != null && Singleton<UIChat>.Instance != null)
				{
					string info = string.Format("<b>Map Info:</b> ID {0} | Name: {1} | Cell: {2}",
						Area.currentArea.ID, Area.currentArea.Name, Entity.mainPlayer.Frame);
					Singleton<UIChat>.Instance.SetText(info);
				}
				break;
			case "listCells":
				if (Entity.mainPlayer != null && Entity.mainPlayer.currentArea != null && Singleton<UIChat>.Instance != null)
				{
					string cells = "<b>Cells:</b> " + string.Join(", ", Entity.mainPlayer.currentArea.Cells.Keys);
					Singleton<UIChat>.Instance.SetText(cells);
				}
				break;
			case "devConsole":
				var obj = Resources.Load("UI/DevConsole") as GameObject;
				if (obj != null) Instantiate(obj);
				break;
		}
	}

	private static void ExecuteVoice(string action, string value)
	{
		var vc = VoiceChatManager.Instance;
		if (vc == null) return;
		switch (action)
		{
			case "toggle":
				vc.ToggleVoice(ParseBool(value));
				break;
			case "mute":
				vc.isMuted = ParseBool(value);
				break;
			case "deafen":
				vc.isDeafened = ParseBool(value);
				break;
			case "volume":
				if (float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float vol))
					vc.SetVoiceVolume(vol);
				break;
			case "mic":
				if (int.TryParse(value, out int idx))
					vc.ChangeMicrophone(idx);
				break;
		}
	}

	private void SendStateSnapshot()
	{
		var t = CodexClientCore.Instance;
		if (t == null) return;

		string player = "";
		string cell = "";
		string mapName = "";
		if (Entity.mainPlayer != null)
		{
			player = SafeField(Entity.mainPlayer.Name);
			cell = SafeField(Entity.mainPlayer.Frame);
		}
		if (Area.currentArea != null)
		{
			mapName = SafeField(Area.currentArea.Name);
		}

		var vc = VoiceChatManager.Instance;
		string voiceOn = vc != null && vc.voiceEnabled ? "1" : "0";
		string voiceMuted = vc != null && vc.isMuted ? "1" : "0";
		string voiceDeaf = vc != null && vc.isDeafened ? "1" : "0";
		string voiceStatus = vc != null ? SafeField(vc.connectionStatus) : "Unavailable";
		string voiceVol = vc != null ? vc.voiceVolume.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "1.00";
		string peerCount = vc != null ? vc.GetActivePeerNames().Count.ToString() : "0";

		string msg = "state"
			+ "\tactivated=" + (t.IsActivated ? "1" : "0")
			+ "\tisEnabled=" + (t.isEnabled ? "1" : "0")
			+ "\tautoTarget=" + (t.autoTarget ? "1" : "0")
			+ "\ttargetByName=" + (t.targetByName ? "1" : "0")
			+ "\tautoAttackSlot0=" + (t.autoAttackSlot0 ? "1" : "0")
			+ "\tautoSkills=" + (t.autoSkills ? "1" : "0")
			+ "\tautoMove=" + (t.autoMove ? "1" : "0")
			+ "\tsmartEvade=" + (t.smartEvade ? "1" : "0")
			+ "\tinfiniteRange=" + (t.infiniteRange ? "1" : "0")
			+ "\tkeepCellOnDeath=" + (t.keepCellOnDeath ? "1" : "0")
			+ "\tnoclip=" + (t.noclip ? "1" : "0")
			+ "\tautoLoot=" + (t.autoLoot ? "1" : "0")
			+ "\tlootMode=" + t.lootMode
			+ "\tmaidEnabled=" + (t.maidEnabled ? "1" : "0")
			+ "\tmaidActive=" + (t.maidActive ? "1" : "0")
			+ "\ttargetSearchNames=" + SafeField(t.targetSearchNames)
			+ "\tlootSearchNames=" + SafeField(t.lootSearchNames)
			+ "\tmaidTargetUsername=" + SafeField(t.maidTargetUsername)
			+ "\tshowMenu=" + (t.showMenu ? "1" : "0")
			+ "\tplayer=" + player
			+ "\tcell=" + cell
			+ "\tmap=" + mapName
			+ "\tvoiceOn=" + voiceOn
			+ "\tvoiceMuted=" + voiceMuted
			+ "\tvoiceDeaf=" + voiceDeaf
			+ "\tvoiceStatus=" + voiceStatus
			+ "\tvoiceVol=" + voiceVol
			+ "\tpeers=" + peerCount;

		lock (writeLock)
		{
			if (currentWriter == null) return;
			try
			{
				currentWriter.WriteLine(msg);
			}
			catch
			{
				currentWriter = null;
			}
		}
	}

	private static string SafeField(string s)
	{
		if (string.IsNullOrEmpty(s)) return "";
		return s.Replace("\t", " ").Replace("\r", " ").Replace("\n", " ");
	}
}
