using System;
using System.Collections.Generic;
using System.Reflection;
using Pixelplacement;
using UnityEngine;

public class SmartEvadeManager : MonoBehaviour
{
	public static SmartEvadeManager Instance { get; private set; }

	public bool IsEvading { get; private set; }
	public bool IsManualOverride => Time.time < manualOverrideUntil;

	private const float PollInterval = 0.02f;
	private const float DangerPadding = 0.55f;
	private const float SafeMargin = 0.45f;
	private const float RelaxedSafeMargin = 0.15f;
	private const float ManualYieldSeconds = 0.35f;
	private const float MissileWidth = 1.9f;
	private const float MissileLookAheadSec = 1.25f;
	private const float LaserLookAheadSec = 0.55f;
	private const int DirectionSamples = 24;
	private static readonly float[] SampleRadii = { 0.4f, 0.9f, 1.5f, 2.2f, 3.1f, 4.2f, 5.5f, 7.0f, 9.0f };
	private static readonly float[] LaserPreviewTimes = { 0f, 0.18f, 0.36f, 0.55f };

	private float pollTimer;
	private float manualOverrideUntil;
	private bool hasEvadeTarget;
	private Vector3 evadeTargetLocal;
	private int lastLoggedBeamId;

	private readonly List<HazardZone> hazards = new List<HazardZone>(48);
	private readonly List<Vector2> candidates = new List<Vector2>(256);
	private readonly HashSet<int> excludedColliderIds = new HashSet<int>();

	private static FieldInfo fiSafeGO;
	private static FieldInfo fiSafeCollider;
	private static FieldInfo fiSafeBackdropCollider;
	private static FieldInfo fiWaveGos;
	private static FieldInfo fiWaveCols;
	private static FieldInfo fiWaveOrder;
	private static FieldInfo fiWaveLanded;
	private static FieldInfo fiAimLength;
	private static FieldInfo fiAimWidth;
	private static FieldInfo fiAimDuration;
	private static FieldInfo fiAimStart;
	private static FieldInfo fiBeamCaster;
	private static FieldInfo fiBeamDir;
	private static FieldInfo fiBeamTotal;
	private static FieldInfo fiBeamStartDeg;
	private static FieldInfo fiBeamDeg;
	private static FieldInfo fiBeamSpeed;
	private static FieldInfo fiBeamMaxSpeed;
	private static FieldInfo fiBeamAccel;
	private static FieldInfo fiBeamWindUp;
	private static FieldInfo fiBeamStartAt;
	private static FieldInfo fiBeamChase;
	private static FieldInfo fiMoveCollider;
	private static FieldInfo fiFillType;
	private static FieldInfo fiMoveSpeed;
	private static FieldInfo fiBoltDir;
	private static FieldInfo fiBoltSpeed;
	private static FieldInfo fiBoltMax;
	private static FieldInfo fiBoltTravelled;
	private static FieldInfo fiBoltFrame;

	private struct HazardZone
	{
		public HazardKind Kind;
		public Vector2 Center;
		public Vector2 HalfExtents;
		public Vector2 InnerHalfExtents;
		public Vector2 Right;
		public Vector2 Up;
		public float OuterRadius;
		public float InnerRadius;
	}

	private enum HazardKind
	{
		Circle,
		OBB
	}

	private void Awake()
	{
		if (Instance == null)
		{
			Instance = this;
			CacheReflectionFields();
		}
		else if (Instance != this)
		{
			Destroy(this);
		}
	}

	private void OnDestroy()
	{
		if (Instance == this)
		{
			Instance = null;
		}
	}

	private static void CacheReflectionFields()
	{
		const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
		fiSafeGO = typeof(SafeTile).GetField("SafeGO", flags);
		fiSafeCollider = typeof(SafeTile).GetField("safeStCollider", flags);
		fiSafeBackdropCollider = typeof(SafeTile).GetField("stCollider", flags);
		fiWaveGos = typeof(WaveTile).GetField("gos", flags);
		fiWaveCols = typeof(WaveTile).GetField("cols", flags);
		fiWaveOrder = typeof(WaveTile).GetField("order", flags);
		fiWaveLanded = typeof(WaveTile).GetField("landed", flags);
		fiAimLength = typeof(AimBar).GetField("length", flags);
		fiAimWidth = typeof(AimBar).GetField("width", flags);
		fiAimDuration = typeof(AimBar).GetField("duration", flags);
		fiAimStart = typeof(AimBar).GetField("start", flags);
		fiBeamCaster = typeof(BeamTile).GetField("caster", flags);
		fiBeamDir = typeof(BeamTile).GetField("dir", flags);
		fiBeamTotal = typeof(BeamTile).GetField("total", flags);
		fiBeamStartDeg = typeof(BeamTile).GetField("startDeg", flags);
		fiBeamDeg = typeof(BeamTile).GetField("deg", flags);
		fiBeamSpeed = typeof(BeamTile).GetField("speed", flags);
		fiBeamMaxSpeed = typeof(BeamTile).GetField("maxSpeed", flags);
		fiBeamAccel = typeof(BeamTile).GetField("accel", flags);
		fiBeamWindUp = typeof(BeamTile).GetField("windUp", flags);
		fiBeamStartAt = typeof(BeamTile).GetField("startAt", flags);
		fiBeamChase = typeof(BeamTile).GetField("chase", flags);
		fiMoveCollider = typeof(MoveTile).GetField("stCollider", flags);
		fiFillType = typeof(SingleTileCollider).GetField("fillType", flags);
		fiMoveSpeed = typeof(EntityMovementUpdater).GetField("moveSpeed", flags);
		fiBoltDir = typeof(MonsterBolt).GetField("dir", flags);
		fiBoltSpeed = typeof(MonsterBolt).GetField("speed", flags);
		fiBoltMax = typeof(MonsterBolt).GetField("max", flags);
		fiBoltTravelled = typeof(MonsterBolt).GetField("travelled", flags);
		fiBoltFrame = typeof(MonsterBolt).GetField("frame", flags);
	}

	private static bool HasManualMovementInput()
	{
		bool keys = Input.GetKey(KeyCode.W) || Input.GetKey(KeyCode.A) ||
		            Input.GetKey(KeyCode.S) || Input.GetKey(KeyCode.D) ||
		            Input.GetKey(KeyCode.UpArrow) || Input.GetKey(KeyCode.DownArrow) ||
		            Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.RightArrow);
		if (keys) return true;

		try
		{
			if (InputManager.MoveVector.sqrMagnitude > 0.05f) return true;
			if (Input.GetMouseButton(0) && !InputManager.IsPointerOverUI(Input.mousePosition)) return true;
		}
		catch { }
		return false;
	}

	private void Update()
	{
		var core = CodexClientCore.Instance;
		if (core == null || !core.isEnabled || !core.smartEvade)
		{
			ClearEvadeState();
			return;
		}

		// Always yield to manual keyboard/mouse movement so player retains full control
		if (HasManualMovementInput())
		{
			manualOverrideUntil = Time.time + ManualYieldSeconds;
			ClearEvadeState();
			return;
		}
		if (Time.time < manualOverrideUntil)
		{
			ClearEvadeState();
			return;
		}

		pollTimer += Time.deltaTime;
		if (pollTimer < PollInterval)
		{
			return;
		}
		pollTimer = 0f;

		Player mainPlayer = Entity.mainPlayer;
		if (mainPlayer == null || mainPlayer.getGameObject() == null || mainPlayer.currentState == Entity.State.Dead)
		{
			ClearEvadeState();
			return;
		}

		EntityMovementUpdater mover = mainPlayer.getGameObject().GetComponent<EntityMovementUpdater>();
		if (mover == null || mainPlayer.isRooted || mainPlayer.isMovementBlocked)
		{
			ClearEvadeState();
			return;
		}

		Transform container = Singleton<Game>.Instance != null && Singleton<Game>.Instance.EntitiesContainer != null
			? Singleton<Game>.Instance.EntitiesContainer.transform
			: null;
		if (container == null)
		{
			ClearEvadeState();
			return;
		}

		Vector3 playerLocal = mainPlayer.GetFootprintLocalPosition();
		Vector2 playerPos = new Vector2(playerLocal.x, playerLocal.y);
		float walkSpeed = GetWalkSpeed(mover);

		excludedColliderIds.Clear();

		// Priority 1: Green SafeTile (must move INSIDE the safe circle)
		if (TryHandleSafeTiles(container, mover, playerPos, playerLocal.z, walkSpeed))
		{
			return;
		}

		// Priority 2: Massive dragon-head / 3/4-map sweeping laser (move to safe blind-spot corner)
		if (TryHandleWideSweepLasers(container, mover, playerPos, playerLocal.z, walkSpeed, core.noclip))
		{
			return;
		}

		// Priority 3: Multi-layer Donut / WaveTile (3-layer: inner -> retreat, middle -> closer, outer -> advance DEEP inside!)
		if (TryHandleWaveTiles(container, mover, playerPos, playerLocal.z, walkSpeed, core.noclip))
		{
			return;
		}

		// Priority 4: Collect all remaining active hazards (SingleTile, Cluster, Track, Burst, AimBar, narrow Beam, Move, Missile)
		CollectHazards(container);
		if (hazards.Count == 0)
		{
			ClearEvadeState();
			return;
		}

		bool inDangerNow = IsPointInAnyHazard(playerPos, DangerPadding);
		if (!inDangerNow)
		{
			if (IsEvading)
			{
				ClearEvadeState();
			}
			return;
		}

		if (TryFindNearestSafePoint(container, mover, playerPos, core.noclip, out Vector2 bestSafe))
		{
			if (hasEvadeTarget)
			{
				Vector2 existing = new Vector2(evadeTargetLocal.x, evadeTargetLocal.y);
				float existingDist = Vector2.Distance(playerPos, existing);
				float newDist = Vector2.Distance(playerPos, bestSafe);
				bool existingSafe = !IsPointInAnyHazard(existing, RelaxedSafeMargin);
				if (existingSafe && existingDist > 0.2f && existingDist <= newDist + 0.45f)
				{
					IsEvading = true;
					mover.walkTo(evadeTargetLocal, walkSpeed);
					return;
				}
			}

			MoveToEvadePoint(mover, bestSafe, playerLocal.z, walkSpeed);
		}
	}

	private void MoveToEvadePoint(EntityMovementUpdater mover, Vector2 dest, float z, float walkSpeed)
	{
		evadeTargetLocal = new Vector3(dest.x, dest.y, z);
		hasEvadeTarget = true;
		IsEvading = true;
		mover.walkTo(evadeTargetLocal, walkSpeed);
	}

	private void ClearEvadeState()
	{
		IsEvading = false;
		hasEvadeTarget = false;
	}

	private static float GetWalkSpeed(EntityMovementUpdater mover)
	{
		try
		{
			if (fiMoveSpeed != null)
			{
				object val = fiMoveSpeed.GetValue(mover);
				if (val is int ms && ms > 0)
				{
					return Mathf.Max(ms, 10f);
				}
			}
		}
		catch { }
		return 12f;
	}

	private bool TryHandleSafeTiles(Transform container, EntityMovementUpdater mover, Vector2 playerPos, float z, float walkSpeed)
	{
		SafeTile[] safeTiles = UnityEngine.Object.FindObjectsByType<SafeTile>(FindObjectsSortMode.None);
		if (safeTiles == null || safeTiles.Length == 0)
		{
			return false;
		}

		bool handled = false;
		float bestDist = float.MaxValue;
		Vector2 bestCenter = playerPos;
		bool alreadyInside = false;

		for (int i = 0; i < safeTiles.Length; i++)
		{
			SafeTile st = safeTiles[i];
			if (st == null) continue;

			SingleTileCollider backdrop = fiSafeBackdropCollider?.GetValue(st) as SingleTileCollider;
			if (backdrop != null) excludedColliderIds.Add(backdrop.GetInstanceID());

			SingleTileCollider safeCol = fiSafeCollider?.GetValue(st) as SingleTileCollider;
			if (safeCol == null || safeCol.Finished) continue;
			excludedColliderIds.Add(safeCol.GetInstanceID());

			GameObject safeGo = fiSafeGO?.GetValue(st) as GameObject;
			if (safeGo == null) continue;

			Vector2 center = GetLocalXY(container, safeGo.transform.position);
			float radius = GetCircleRadiusLocal(container, safeCol, safeGo.transform);
			if (radius <= 0.1f) continue;

			handled = true;
			float dist = Vector2.Distance(playerPos, center);
			if (dist <= Mathf.Max(radius - SafeMargin, radius * 0.55f))
			{
				alreadyInside = true;
				break;
			}
			if (dist < bestDist)
			{
				bestDist = dist;
				bestCenter = center;
			}
		}

		if (!handled) return false;
		if (alreadyInside)
		{
			IsEvading = true;
			hasEvadeTarget = false;
			return true;
		}

		MoveToEvadePoint(mover, bestCenter, z, walkSpeed);
		return true;
	}

	// Handles massive sweeping lasers (like Aisha's dragon head beam covering >= 180° / 3/4 of the map).
	// Sends the player to the un-swept blind-spot corner (top-left / top-right behind the laser pivot).
	private bool TryHandleWideSweepLasers(Transform container, EntityMovementUpdater mover, Vector2 playerPos, float z, float walkSpeed, bool allowNoclip)
	{
		BeamTile[] beams = UnityEngine.Object.FindObjectsByType<BeamTile>(FindObjectsSortMode.None);
		if (beams == null || beams.Length == 0)
		{
			return false;
		}

		float containerScaleX = Mathf.Max(Mathf.Abs(container.lossyScale.x), 0.0001f);
		Vector3 playerWorld = container.TransformPoint(new Vector3(playerPos.x, playerPos.y, 0f));

		for (int i = 0; i < beams.Length; i++)
		{
			BeamTile beam = beams[i];
			if (beam == null || beam.Spin == null || beam.Arm == null) continue;

			Monster caster = fiBeamCaster?.GetValue(beam) as Monster;
			if (caster != null && caster.currentState == Entity.State.Dead) continue;

			Entity chase = fiBeamChase?.GetValue(beam) as Entity;
			if (chase != null) continue;

			float total = GetFloatField(fiBeamTotal, beam, 360f);
			if (total < 170f) continue; // Narrow lasers are handled analytically in CollectHazards

			Vector2 pivot = GetLocalXY(container, beam.transform.position);
			float armLen = Mathf.Abs(beam.Arm.lossyScale.x / containerScaleX);
			float startDeg = GetFloatField(fiBeamStartDeg, beam, 0f);
			float dir = GetFloatField(fiBeamDir, beam, 1f);
			if (Mathf.Abs(dir) < 0.01f) dir = 1f;
			dir = Mathf.Sign(dir);

			float distFromPivot = Vector2.Distance(playerPos, pivot);

			Vector2 safeDest;
			if (total < 350f)
			{
				// Exact middle of the un-swept blind-spot sector:
				// e.g. sweep 12:00 (90°) CW (dir=-1) total 300° -> 10:00 (150°) => gap=60°, safeCenter=120° (11:00!)
				float gapDeg = 360f - total;
				float safeCenterDeg = startDeg - dir * (gapDeg * 0.5f);
				float playerAngle = Mathf.Atan2(playerPos.y - pivot.y, playerPos.x - pivot.x) * Mathf.Rad2Deg;
				float deltaFromSafe = Mathf.Abs(Mathf.DeltaAngle(playerAngle, safeCenterDeg));

				// Already safely inside the blind spot (far enough from sweep edges)?
				if (deltaFromSafe <= Mathf.Max(gapDeg * 0.35f, 12f) && distFromPivot >= 1.5f)
				{
					IsEvading = true;
					hasEvadeTarget = false;
					return true;
				}

				float rad = safeCenterDeg * Mathf.Deg2Rad;
				Vector2 safeDir = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));

				// Prefer exact safeCenterDeg ray; try moderate-to-close distances first so we stay on the arena floor
				// (avoids aiming above the top wall of the map). NEVER flip to the opposite side of the map!
				float idealDist = Mathf.Clamp(armLen * 0.42f, 3.0f, 5.5f);
				safeDest = pivot + safeDir * idealDist;

				if (!allowNoclip)
				{
					float[] tryDists = { idealDist, 3.2f, 4.2f, 2.4f, 5.5f, 6.8f, 1.9f };
					float[] angleOffsets = { 0f, -6f, 6f, -12f, 12f };
					bool foundClear = false;
					for (int a = 0; a < angleOffsets.Length && !foundClear; a++)
					{
						float offset = angleOffsets[a];
						if (Mathf.Abs(offset) > gapDeg * 0.32f) continue;
						float testRad = (safeCenterDeg + offset) * Mathf.Deg2Rad;
						Vector2 testDir = new Vector2(Mathf.Cos(testRad), Mathf.Sin(testRad));
						for (int k = 0; k < tryDists.Length; k++)
						{
							Vector2 cand = pivot + testDir * tryDists[k];
							Vector3 candWorld = container.TransformPoint(new Vector3(cand.x, cand.y, 0f));
							if (!mover.ScanPathForBlockers(playerWorld, candWorld))
							{
								safeDest = cand;
								foundClear = true;
								break;
							}
						}
					}
					// If every raycast hit a blocker (e.g. obstacle between player and pivot),
					// still walk toward the EXACT blind-spot direction (11 o'clock) — never flip to the wrong side!
				}

				int beamId = beam.GetInstanceID();
				if (beamId != lastLoggedBeamId)
				{
					lastLoggedBeamId = beamId;
					Debug.Log($"[SmartEvade] WideLaser pivot=({pivot.x:F1},{pivot.y:F1}) start={startDeg:F1} dir={dir:F0} total={total:F1} safeDeg={safeCenterDeg:F1} dest=({safeDest.x:F1},{safeDest.y:F1})");
				}
			}
			else
			{
				// Full 360° beam: stay safely behind the trailing edge of the beam
				float curDeg = beam.Spin.eulerAngles.z - container.eulerAngles.z;
				float behindDeg = curDeg - dir * 42f;
				float rad = behindDeg * Mathf.Deg2Rad;
				float orbitDist = Mathf.Clamp(distFromPivot, 2.5f, 5.0f);
				safeDest = pivot + new Vector2(Mathf.Cos(rad), Mathf.Sin(rad)) * orbitDist;
			}

			if (Vector2.Distance(playerPos, safeDest) <= 0.4f)
			{
				IsEvading = true;
				hasEvadeTarget = false;
				return true;
			}

			MoveToEvadePoint(mover, safeDest, z, walkSpeed);
			return true;
		}

		return false;
	}

	// Exact multi-layer solver for WaveTile (e.g., 3-layer donut):
	// - Innermost layer (0): must retreat OUTWARD past outer edge.
	// - Middle layer: can step DEEP inward OR cleanly outward (picks closer).
	// - Outermost layer (last): must advance DEEP inward into the center hole (far enough to fully clear!).
	private bool TryHandleWaveTiles(Transform container, EntityMovementUpdater mover, Vector2 playerPos, float z, float walkSpeed, bool allowNoclip)
	{
		WaveTile[] waves = UnityEngine.Object.FindObjectsByType<WaveTile>(FindObjectsSortMode.None);
		if (waves == null || waves.Length == 0)
		{
			return false;
		}

		Vector3 playerWorld = container.TransformPoint(new Vector3(playerPos.x, playerPos.y, 0f));

		for (int w = 0; w < waves.Length; w++)
		{
			WaveTile wave = waves[w];
			if (wave == null) continue;

			var gos = fiWaveGos?.GetValue(wave) as List<GameObject>;
			var cols = fiWaveCols?.GetValue(wave) as List<SingleTileCollider>;
			var order = fiWaveOrder?.GetValue(wave) as List<int>;
			if (gos == null || cols == null || order == null || gos.Count == 0 || cols.Count == 0) continue;

			for (int i = 0; i < cols.Count; i++)
			{
				if (cols[i] != null) excludedColliderIds.Add(cols[i].GetInstanceID());
			}

			int landed = 0;
			try
			{
				object lObj = fiWaveLanded?.GetValue(wave);
				if (lObj is int li) landed = li;
			}
			catch { }

			if (landed >= order.Count) continue;

			int activeIdx = order[landed];
			if (activeIdx < 0 || activeIdx >= gos.Count || activeIdx >= cols.Count) continue;

			GameObject activeGo = gos[activeIdx];
			SingleTileCollider activeCol = cols[activeIdx];
			if (activeGo == null || activeCol == null) continue;

			Vector2 center = GetLocalXY(container, activeGo.transform.position);
			Vector2 activeHalf = GetLocalHalfExtents(container, activeCol);
			if (activeHalf.x < 0.05f && activeHalf.y < 0.05f) continue;

			Vector2 innerHalf = Vector2.zero;
			if (activeIdx > 0 && cols[activeIdx - 1] != null)
			{
				innerHalf = GetLocalHalfExtents(container, cols[activeIdx - 1]);
			}

			Vector2 delta = playerPos - center;
			float dist = delta.magnitude;
			Vector2 dirFromCenter = dist > 0.05f ? delta / dist : Vector2.right;

			bool inActiveRing;
			if (!wave.Rectangle)
			{
				float outerR = Mathf.Max(activeHalf.x, activeHalf.y);
				float innerR = activeIdx > 0 ? Mathf.Max(innerHalf.x, innerHalf.y) : 0f;

				// Check if player is inside (or dangerously close to) this active ring
				if (activeIdx == 0)
				{
					inActiveRing = dist <= outerR + DangerPadding;
				}
				else
				{
					inActiveRing = dist >= innerR - DangerPadding && dist <= outerR + DangerPadding;
				}

				if (!inActiveRing) continue;

				bool isLastLayer = activeIdx == gos.Count - 1;
				Vector2 dest;
				if (activeIdx == 0)
				{
					// Awal: HARUS mundur keluar jauh melewati tepi lapisan 0
					dest = center + dirFromCenter * (outerR + 1.05f);
				}
				else if (isLastLayer)
				{
					// Akhir: HARUS maju DALAM ke area tengah aman agar tidak tersenggol pinggir donut terluar!
					float deepInnerR = Mathf.Max(0f, innerR * 0.42f);
					dest = innerR <= 1.2f ? center : center + dirFromCenter * Mathf.Min(dist * 0.4f, deepInnerR);
				}
				else
				{
					// Tengah: bisa maju (dalam ke lubang aman) atau mundur (keluar ring aktif), pilih yang terdekat
					float deepInnerR = Mathf.Max(0f, innerR - Mathf.Max(0.9f, innerR * 0.25f));
					Vector2 inDest = innerR <= 1.0f ? center : center + dirFromCenter * deepInnerR;
					Vector2 outDest = center + dirFromCenter * (outerR + 1.05f);
					bool inBlocked = !allowNoclip && mover.ScanPathForBlockers(playerWorld, container.TransformPoint(new Vector3(inDest.x, inDest.y, 0f)));
					bool outBlocked = !allowNoclip && mover.ScanPathForBlockers(playerWorld, container.TransformPoint(new Vector3(outDest.x, outDest.y, 0f)));
					if (inBlocked && !outBlocked) dest = outDest;
					else if (outBlocked && !inBlocked) dest = inDest;
					else dest = Vector2.Distance(playerPos, inDest) <= Vector2.Distance(playerPos, outDest) ? inDest : outDest;
				}

				if (Vector2.Distance(playerPos, dest) <= 0.25f)
				{
					IsEvading = true;
					hasEvadeTarget = false;
					return true;
				}
				MoveToEvadePoint(mover, dest, z, walkSpeed);
				return true;
			}
			else
			{
				// Rectangular WaveTile (same 3-layer logic)
				float px = Mathf.Abs(delta.x);
				float py = Mathf.Abs(delta.y);
				bool insideOuter = px <= activeHalf.x + DangerPadding && py <= activeHalf.y + DangerPadding;
				bool insideInner = activeIdx > 0 && px < innerHalf.x - DangerPadding && py < innerHalf.y - DangerPadding;
				inActiveRing = insideOuter && !insideInner;

				if (!inActiveRing) continue;

				bool isLastLayer = activeIdx == gos.Count - 1;
				float signX = delta.x >= 0f ? 1f : -1f;
				float signY = delta.y >= 0f ? 1f : -1f;

				Vector2 outDestX = new Vector2(center.x + signX * (activeHalf.x + 1.05f), playerPos.y);
				Vector2 outDestY = new Vector2(playerPos.x, center.y + signY * (activeHalf.y + 1.05f));
				Vector2 outDest = Vector2.Distance(playerPos, outDestX) <= Vector2.Distance(playerPos, outDestY) ? outDestX : outDestY;

				Vector2 inDest = new Vector2(
					center.x + Mathf.Clamp(delta.x * 0.45f, -innerHalf.x * 0.45f, innerHalf.x * 0.45f),
					center.y + Mathf.Clamp(delta.y * 0.45f, -innerHalf.y * 0.45f, innerHalf.y * 0.45f));

				Vector2 dest;
				if (activeIdx == 0)
				{
					dest = outDest;
				}
				else if (isLastLayer)
				{
					dest = inDest;
				}
				else
				{
					dest = Vector2.Distance(playerPos, inDest) <= Vector2.Distance(playerPos, outDest) ? inDest : outDest;
				}

				MoveToEvadePoint(mover, dest, z, walkSpeed);
				return true;
			}
		}

		return false;
	}

	private void CollectHazards(Transform container)
	{
		hazards.Clear();

		// 1. SingleTileCollider (HitTiles, ClusterTile, TrackTile, BurstCircle — excludes SafeTile, WaveTile, AimBar)
		SingleTileCollider[] cols = UnityEngine.Object.FindObjectsByType<SingleTileCollider>(FindObjectsSortMode.None);
		if (cols != null)
		{
			for (int i = 0; i < cols.Length; i++)
			{
				SingleTileCollider col = cols[i];
				if (col == null || !col.Started || col.Finished) continue;
				if (excludedColliderIds.Contains(col.GetInstanceID())) continue;

				if (col.GetComponentInParent<PlaceholderTile>() != null || col.GetComponentInParent<AimBar>() != null)
				{
					continue;
				}

				if (!IsColliderVisible(col)) continue;
				if (IsSafeOrMarkerColor(col)) continue;

				if (TryBuildHazardFromSingleTile(container, col, out HazardZone hz))
				{
					hazards.Add(hz);
				}
			}
		}

		// 2. AimBar (NodeAimTelegraph - rotated line telegraph)
		AimBar[] aims = UnityEngine.Object.FindObjectsByType<AimBar>(FindObjectsSortMode.None);
		if (aims != null)
		{
			for (int i = 0; i < aims.Length; i++)
			{
				AimBar aim = aims[i];
				if (aim == null) continue;

				float length = GetFloatField(fiAimLength, aim, 0f);
				float width = GetFloatField(fiAimWidth, aim, 0f);
				if (length <= 0.1f || width <= 0.05f) continue;

				float duration = GetFloatField(fiAimDuration, aim, 0f);
				float start = GetFloatField(fiAimStart, aim, 0f);
				if (duration > 0f && Time.time - start >= duration) continue;

				Vector3 localPos = container.InverseTransformPoint(aim.transform.position);
				float angleRad = (aim.transform.eulerAngles.z - container.eulerAngles.z) * Mathf.Deg2Rad;
				Vector2 right = new Vector2(Mathf.Cos(angleRad), Mathf.Sin(angleRad));
				Vector2 up = new Vector2(-right.y, right.x);
				float halfLen = length * 0.5f;

				hazards.Add(new HazardZone
				{
					Kind = HazardKind.OBB,
					Center = new Vector2(localPos.x, localPos.y) + right * halfLen,
					HalfExtents = new Vector2(halfLen, width * 0.5f),
					Right = right,
					Up = up
				});
			}
		}

		// 3. Narrow BeamTile (total < 170°) or chasing BeamTile
		BeamTile[] beams = UnityEngine.Object.FindObjectsByType<BeamTile>(FindObjectsSortMode.None);
		if (beams != null)
		{
			float containerScaleX = Mathf.Max(Mathf.Abs(container.lossyScale.x), 0.0001f);
			float containerScaleY = Mathf.Max(Mathf.Abs(container.lossyScale.y), 0.0001f);
			float containerRotZ = container.eulerAngles.z;

			for (int i = 0; i < beams.Length; i++)
			{
				BeamTile beam = beams[i];
				if (beam == null || beam.Spin == null || beam.Arm == null) continue;

				Monster caster = fiBeamCaster?.GetValue(beam) as Monster;
				if (caster != null && caster.currentState == Entity.State.Dead) continue;

				Vector2 pivot = GetLocalXY(container, beam.transform.position);
				float armLen = Mathf.Abs(beam.Arm.lossyScale.x / containerScaleX);
				float armWidth = Mathf.Abs(beam.Arm.lossyScale.y / containerScaleY);
				if (armLen <= 0.1f || armWidth <= 0.05f) continue;

				float halfLen = armLen * 0.5f;
				float halfWidth = armWidth * 0.5f;
				float curDeg = beam.Spin.eulerAngles.z - containerRotZ;

				float dir = GetFloatField(fiBeamDir, beam, 1f);
				float speed = GetFloatField(fiBeamSpeed, beam, 90f);
				float maxSpeed = Mathf.Max(speed, GetFloatField(fiBeamMaxSpeed, beam, speed));
				float accel = Mathf.Max(0f, GetFloatField(fiBeamAccel, beam, 0f));
				float windUp = Mathf.Max(0f, GetFloatField(fiBeamWindUp, beam, 0f));
				float startAt = GetFloatField(fiBeamStartAt, beam, Time.time);
				float elapsed = Time.time - startAt;
				Entity chase = fiBeamChase?.GetValue(beam) as Entity;

				AddBeamArm(pivot, curDeg, halfLen, halfWidth);

				if (chase == null && elapsed + LaserLookAheadSec >= windUp)
				{
					float turnElapsed = Mathf.Max(0f, elapsed - windUp);
					float curSpeed = accel > 0f && turnElapsed < accel
						? speed + ((maxSpeed - speed) / accel) * turnElapsed
						: maxSpeed;
					for (int p = 1; p < LaserPreviewTimes.Length; p++)
					{
						float dt = LaserPreviewTimes[p];
						float futureDeg = curDeg + dir * curSpeed * dt;
						AddBeamArm(pivot, futureDeg, halfLen, halfWidth + 0.15f);
					}
				}
			}
		}

		// 4. MoveTile (moving monster hidden collider)
		MoveTile[] moves = UnityEngine.Object.FindObjectsByType<MoveTile>(FindObjectsSortMode.None);
		if (moves != null)
		{
			for (int i = 0; i < moves.Length; i++)
			{
				MoveTile mt = moves[i];
				if (mt == null) continue;
				SingleTileCollider mc = fiMoveCollider?.GetValue(mt) as SingleTileCollider;
				if (mc == null || mc.Finished) continue;

				if (TryBuildHazardFromSingleTile(container, mc, out HazardZone hz))
				{
					hazards.Add(hz);
				}
			}
		}

		// 5. MonsterBolt (NodeMonsterProjectile - incoming enemy missiles)
		MonsterBolt[] bolts = UnityEngine.Object.FindObjectsByType<MonsterBolt>(FindObjectsSortMode.None);
		if (bolts != null && bolts.Length > 0 && Entity.mainPlayer != null)
		{
			string myFrame = Entity.mainPlayer.Frame;
			for (int i = 0; i < bolts.Length; i++)
			{
				MonsterBolt bolt = bolts[i];
				if (bolt == null) continue;

				string boltFrame = fiBoltFrame?.GetValue(bolt) as string;
				if (!string.IsNullOrEmpty(boltFrame) && boltFrame != myFrame) continue;

				float speed = GetFloatField(fiBoltSpeed, bolt, 0f);
				float maxDist = GetFloatField(fiBoltMax, bolt, 0f);
				float travelled = GetFloatField(fiBoltTravelled, bolt, 0f);
				float remaining = Mathf.Max(0f, maxDist - travelled);
				if (remaining <= 0.1f || speed <= 0.05f) continue;

				Vector2 dir = Vector2.right;
				if (fiBoltDir != null)
				{
					object dObj = fiBoltDir.GetValue(bolt);
					if (dObj is Vector2 dv && dv.sqrMagnitude > 0.0001f)
					{
						dir = dv.normalized;
					}
				}

				float lookAhead = Mathf.Min(remaining, speed * MissileLookAheadSec);
				if (lookAhead <= 0.15f) continue;

				Vector2 start = GetLocalXY(container, bolt.transform.position);
				Vector2 right = dir;
				Vector2 up = new Vector2(-right.y, right.x);
				float halfLen = lookAhead * 0.5f;

				hazards.Add(new HazardZone
				{
					Kind = HazardKind.OBB,
					Center = start + right * halfLen,
					HalfExtents = new Vector2(halfLen, MissileWidth * 0.5f),
					Right = right,
					Up = up
				});
			}
		}
	}

	private void AddBeamArm(Vector2 pivot, float deg, float halfLen, float halfWidth)
	{
		float rad = deg * Mathf.Deg2Rad;
		Vector2 right = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
		Vector2 up = new Vector2(-right.y, right.x);
		hazards.Add(new HazardZone
		{
			Kind = HazardKind.OBB,
			Center = pivot + right * halfLen,
			HalfExtents = new Vector2(halfLen, halfWidth),
			Right = right,
			Up = up
		});
	}

	private static Vector2 GetLocalHalfExtents(Transform container, SingleTileCollider col)
	{
		SpriteRenderer sr = GetRepresentativeRenderer(col);
		if (sr == null) return Vector2.zero;
		Bounds b = sr.bounds;
		Vector3 minLocal = container.InverseTransformPoint(b.min);
		Vector3 maxLocal = container.InverseTransformPoint(b.max);
		return new Vector2(Mathf.Abs(maxLocal.x - minLocal.x) * 0.5f, Mathf.Abs(maxLocal.y - minLocal.y) * 0.5f);
	}

	private static bool TryBuildHazardFromSingleTile(Transform container, SingleTileCollider col, out HazardZone hz)
	{
		hz = default;
		SpriteRenderer sr = GetRepresentativeRenderer(col);
		if (sr == null)
		{
			return false;
		}

		Bounds b = sr.bounds;
		Vector3 cLocal = container.InverseTransformPoint(b.center);
		Vector3 minLocal = container.InverseTransformPoint(b.min);
		Vector3 maxLocal = container.InverseTransformPoint(b.max);

		float halfX = Mathf.Abs(maxLocal.x - minLocal.x) * 0.5f;
		float halfY = Mathf.Abs(maxLocal.y - minLocal.y) * 0.5f;
		if (halfX < 0.05f && halfY < 0.05f)
		{
			return false;
		}

		float cutoutScale = 0f;
		if (col.Mask2GO != null && col.Mask2GO.activeInHierarchy)
		{
			cutoutScale = Mathf.Clamp01(col.Mask2GO.transform.localScale.x);
		}

		SingleTileCollider.TileFillType fillType = SingleTileCollider.TileFillType.Circle;
		if (fiFillType != null)
		{
			try
			{
				fillType = (SingleTileCollider.TileFillType)fiFillType.GetValue(col);
			}
			catch { }
		}

		if (fillType == SingleTileCollider.TileFillType.Circle)
		{
			float outerR = Mathf.Max(halfX, halfY);
			hz = new HazardZone
			{
				Kind = HazardKind.Circle,
				Center = new Vector2(cLocal.x, cLocal.y),
				OuterRadius = outerR,
				InnerRadius = cutoutScale > 0.02f ? outerR * cutoutScale : 0f
			};
			return true;
		}

		float rotZ = col.transform.eulerAngles.z - container.eulerAngles.z;
		float rad = rotZ * Mathf.Deg2Rad;
		Vector2 right = new Vector2(Mathf.Cos(rad), Mathf.Sin(rad));
		Vector2 up = new Vector2(-right.y, right.x);
		Vector2 halfExt = new Vector2(halfX, halfY);

		hz = new HazardZone
		{
			Kind = HazardKind.OBB,
			Center = new Vector2(cLocal.x, cLocal.y),
			HalfExtents = halfExt,
			InnerHalfExtents = cutoutScale > 0.02f ? halfExt * cutoutScale : Vector2.zero,
			Right = right,
			Up = up
		};
		return true;
	}

	private static SpriteRenderer GetRepresentativeRenderer(SingleTileCollider col)
	{
		if (col.InnerGO != null)
		{
			SpriteRenderer sr = col.InnerGO.GetComponent<SpriteRenderer>();
			if (sr != null) return sr;
		}
		if (col.OuterGO != null)
		{
			SpriteRenderer sr = col.OuterGO.GetComponent<SpriteRenderer>();
			if (sr != null) return sr;
		}
		if (col.Looks != null && col.Looks.Length > 0)
		{
			return col.Looks[0];
		}
		return col.GetComponentInChildren<SpriteRenderer>();
	}

	private static bool IsColliderVisible(SingleTileCollider col)
	{
		if (col.MaskGO != null && col.MaskGO != col.FillGO)
		{
			if (col.MaskGO.activeSelf) return false;
		}
		if (col.Looks != null && col.Looks.Length > 0)
		{
			return col.Looks[0] != null && col.Looks[0].enabled;
		}
		if (col.OuterGO != null)
		{
			SpriteRenderer sr = col.OuterGO.GetComponent<SpriteRenderer>();
			if (sr != null) return sr.enabled;
		}
		return col.gameObject.activeInHierarchy;
	}

	private static bool IsSafeOrMarkerColor(SingleTileCollider col)
	{
		SpriteRenderer sr = (col.Looks != null && col.Looks.Length > 0) ? col.Looks[0] : null;
		if (sr == null && col.OuterGO != null) sr = col.OuterGO.GetComponent<SpriteRenderer>();
		if (sr == null) return false;

		Color c = sr.color;
		if (c.g > 0.72f && c.r < 0.45f) return true;
		return false;
	}

	private bool IsPointInAnyHazard(Vector2 point, float margin)
	{
		for (int i = 0; i < hazards.Count; i++)
		{
			if (SignedDistanceToHazard(point, hazards[i]) <= margin)
			{
				return true;
			}
		}
		return false;
	}

	private float MinClearance(Vector2 point)
	{
		float min = float.MaxValue;
		for (int i = 0; i < hazards.Count; i++)
		{
			float d = SignedDistanceToHazard(point, hazards[i]);
			if (d < min) min = d;
		}
		return min;
	}

	private static float SignedDistanceToHazard(Vector2 p, HazardZone h)
	{
		if (h.Kind == HazardKind.Circle)
		{
			float dist = Vector2.Distance(p, h.Center);
			if (h.InnerRadius > 0.05f)
			{
				if (dist < h.InnerRadius) return h.InnerRadius - dist;
				if (dist > h.OuterRadius) return dist - h.OuterRadius;
				return -Mathf.Min(dist - h.InnerRadius, h.OuterRadius - dist);
			}
			return dist - h.OuterRadius;
		}

		Vector2 d = p - h.Center;
		float px = Mathf.Abs(Vector2.Dot(d, h.Right));
		float py = Mathf.Abs(Vector2.Dot(d, h.Up));

		if (h.InnerHalfExtents.x > 0.05f && h.InnerHalfExtents.y > 0.05f)
		{
			float inX = h.InnerHalfExtents.x - px;
			float inY = h.InnerHalfExtents.y - py;
			float insideCutoutDist = Mathf.Min(inX, inY);
			if (insideCutoutDist > 0f)
			{
				return insideCutoutDist;
			}
			float outX = px - h.HalfExtents.x;
			float outY = py - h.HalfExtents.y;
			if (outX > 0f || outY > 0f)
			{
				return Mathf.Sqrt(Mathf.Max(outX, 0f) * Mathf.Max(outX, 0f) + Mathf.Max(outY, 0f) * Mathf.Max(outY, 0f));
			}
			float distToOuter = Mathf.Min(-outX, -outY);
			float distToInner = Mathf.Sqrt(Mathf.Max(-inX, 0f) * Mathf.Max(-inX, 0f) + Mathf.Max(-inY, 0f) * Mathf.Max(-inY, 0f));
			return -Mathf.Min(distToOuter, distToInner);
		}

		float lx = px - h.HalfExtents.x;
		float ly = py - h.HalfExtents.y;
		if (lx <= 0f && ly <= 0f)
		{
			return Mathf.Max(lx, ly);
		}
		return Mathf.Sqrt(Mathf.Max(lx, 0f) * Mathf.Max(lx, 0f) + Mathf.Max(ly, 0f) * Mathf.Max(ly, 0f));
	}

	private void BuildExitCandidates(Vector2 playerPos)
	{
		candidates.Clear();

		for (int i = 0; i < hazards.Count; i++)
		{
			HazardZone h = hazards[i];
			if (SignedDistanceToHazard(playerPos, h) > DangerPadding) continue;

			if (h.Kind == HazardKind.Circle)
			{
				Vector2 delta = playerPos - h.Center;
				Vector2 dir = delta.sqrMagnitude > 0.0001f ? delta.normalized : Vector2.right;

				candidates.Add(h.Center + dir * (h.OuterRadius + SafeMargin + 0.15f));

				if (h.InnerRadius > RelaxedSafeMargin + 0.15f)
				{
					candidates.Add(h.Center);
					float innerTarget = Mathf.Max(0f, h.InnerRadius * 0.45f);
					candidates.Add(h.Center + dir * innerTarget);
				}
			}
			else
			{
				Vector2 d = playerPos - h.Center;
				float lx = Vector2.Dot(d, h.Right);
				float ly = Vector2.Dot(d, h.Up);

				candidates.Add(h.Center + h.Right * (h.HalfExtents.x + SafeMargin + 0.15f) + h.Up * ly);
				candidates.Add(h.Center - h.Right * (h.HalfExtents.x + SafeMargin + 0.15f) + h.Up * ly);
				candidates.Add(h.Center + h.Right * lx + h.Up * (h.HalfExtents.y + SafeMargin + 0.15f));
				candidates.Add(h.Center + h.Right * lx - h.Up * (h.HalfExtents.y + SafeMargin + 0.15f));

				if (h.InnerHalfExtents.x > RelaxedSafeMargin + 0.15f && h.InnerHalfExtents.y > RelaxedSafeMargin + 0.15f)
				{
					candidates.Add(h.Center);
					float cx = Mathf.Clamp(lx, -(h.InnerHalfExtents.x * 0.45f), h.InnerHalfExtents.x * 0.45f);
					float cy = Mathf.Clamp(ly, -(h.InnerHalfExtents.y * 0.45f), h.InnerHalfExtents.y * 0.45f);
					candidates.Add(h.Center + h.Right * cx + h.Up * cy);
				}
			}
		}

		for (int ri = 0; ri < SampleRadii.Length; ri++)
		{
			float radius = SampleRadii[ri];
			for (int di = 0; di < DirectionSamples; di++)
			{
				float angle = (Mathf.PI * 2f * di) / DirectionSamples;
				candidates.Add(playerPos + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius);
			}
		}
	}

	private bool TryFindNearestSafePoint(
		Transform container,
		EntityMovementUpdater mover,
		Vector2 playerPos,
		bool allowNoclip,
		out Vector2 bestPoint)
	{
		BuildExitCandidates(playerPos);

		Vector3 playerWorld = container.TransformPoint(new Vector3(playerPos.x, playerPos.y, 0f));

		if (PickNearestSafe(container, mover, playerPos, playerWorld, allowNoclip, SafeMargin, out bestPoint))
		{
			return true;
		}
		if (PickNearestSafe(container, mover, playerPos, playerWorld, allowNoclip, RelaxedSafeMargin, out bestPoint))
		{
			return true;
		}

		bestPoint = playerPos;
		float maxClear = float.NegativeInfinity;
		bool found = false;
		for (int i = 0; i < candidates.Count; i++)
		{
			Vector2 c = candidates[i];
			float clearance = MinClearance(c);
			if (clearance > maxClear)
			{
				maxClear = clearance;
				bestPoint = c;
				found = true;
			}
		}
		return found;
	}

	private bool PickNearestSafe(
		Transform container,
		EntityMovementUpdater mover,
		Vector2 playerPos,
		Vector3 playerWorld,
		bool allowNoclip,
		float minRequiredClearance,
		out Vector2 bestPoint)
	{
		bestPoint = playerPos;
		float bestDist = float.MaxValue;
		float bestClear = float.NegativeInfinity;
		bool found = false;

		for (int i = 0; i < candidates.Count; i++)
		{
			Vector2 c = candidates[i];
			float dist = Vector2.Distance(playerPos, c);
			if (found && dist > bestDist + 0.15f)
			{
				continue;
			}

			float clearance = MinClearance(c);
			if (clearance < minRequiredClearance)
			{
				continue;
			}

			if (!allowNoclip)
			{
				Vector3 candWorld = container.TransformPoint(new Vector3(c.x, c.y, 0f));
				if (mover.ScanPathForBlockers(playerWorld, candWorld))
				{
					continue;
				}
			}

			if (!found || dist < bestDist - 0.15f || (Mathf.Abs(dist - bestDist) <= 0.15f && clearance > bestClear))
			{
				bestDist = dist;
				bestClear = clearance;
				bestPoint = c;
				found = true;
			}
		}
		return found;
	}

	private static Vector2 GetLocalXY(Transform container, Vector3 worldPos)
	{
		Vector3 local = container.InverseTransformPoint(worldPos);
		return new Vector2(local.x, local.y);
	}

	private static float GetCircleRadiusLocal(Transform container, SingleTileCollider col, Transform fallback)
	{
		SpriteRenderer sr = GetRepresentativeRenderer(col);
		if (sr != null)
		{
			Bounds b = sr.bounds;
			Vector3 minL = container.InverseTransformPoint(b.min);
			Vector3 maxL = container.InverseTransformPoint(b.max);
			return Mathf.Max(Mathf.Abs(maxL.x - minL.x), Mathf.Abs(maxL.y - minL.y)) * 0.5f;
		}
		return Mathf.Abs(fallback.localScale.x) * 0.5f;
	}

	private static float GetFloatField(FieldInfo fi, object obj, float fallback)
	{
		if (fi == null || obj == null) return fallback;
		try
		{
			object v = fi.GetValue(obj);
			if (v is float f) return f;
		}
		catch { }
		return fallback;
	}
}
