// On foot at a port. PORT, HOUR, DX, DZ are filled in by the caller.
var port = Port.ports[PORT].transform; var isl = Refs.islands[ISLAND];
yield return P.Go(() => port.position + new Vector3(0f, 2.5f, 0f), () => port.position);
P.FreezeWorld(45f, 5f, HOURf);
yield return P.Seconds(4f);
var c = Camera.main.transform.position; float best = -1f; float yaw = 0f;
// face the direction with the most scenery
var rs = Object.FindObjectsOfType<MeshRenderer>().Where(r => r.enabled && Vector3.Distance(r.bounds.center, c) < 120f && r.bounds.size.magnitude < 60f).Select(r => r.bounds.center).ToArray();
for (int a = 0; a < 360; a += 15) { var d = Quaternion.Euler(0, a, 0) * Vector3.forward; int n = rs.Count(q => Vector3.Angle(d, q - c) < 40f); if (n > best) { best = n; yaw = a; } }
P.Look(c + Quaternion.Euler(0, yaw, 0) * Vector3.forward * 20f);
yield return P.Seconds(5f);
P.Result = "port=" + port.name + " cam=" + (c - port.position) + " yaw=" + yaw + " near=" + best;
