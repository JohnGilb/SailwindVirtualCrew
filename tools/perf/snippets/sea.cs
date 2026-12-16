// Brig in open water off Gold Rock, every sail set, wind abeam; view forward along the deck.
var boat = GameState.currentBoat.parent.GetComponent<Rigidbody>() ? GameState.currentBoat.parent : GameState.currentBoat;
if (!boat.GetComponent<Rigidbody>()) boat = GameState.lastBoat;
var rb = boat.GetComponent<Rigidbody>(); var ropes = boat.GetComponent<BoatMooringRopes>();
ropes.UnmoorAllRopes(); var anchor = ropes.GetAnchorController(); if (anchor) anchor.ResetAnchor();
var isl = Object.FindObjectsOfType<IslandHorizon>().First(i => i.islandIndex == 1).transform.position;
var pos = new Vector3(isl.x + 1523f, boat.position.y, isl.z - 1093f);
GameState.recovering = true;
rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero;
boat.SetPositionAndRotation(pos, Quaternion.Euler(0f, 135f, 0f)); rb.position = pos; rb.rotation = boat.rotation; Physics.SyncTransforms();
yield return P.Seconds(6f);
GameState.recovering = false;
P.FreezeWorld(45f, 8f, 10f);
foreach (var r in Object.FindObjectsOfType<RopeControllerSailReef>().Where(r => r.sail && r.sail.transform.IsChildOf(boat))) r.currentLength = r.reverseReefing ? 0f : 1f;
yield return P.Seconds(15f);
P.Look(Camera.main.transform.position + boat.forward * 20f + Vector3.up * 2f);
yield return P.Seconds(2f);
P.Result = boat.name + " sails=" + Object.FindObjectsOfType<Sail>().Count(s => s.transform.IsChildOf(boat)) + " v=" + rb.velocity.magnitude + " cam=" + boat.InverseTransformPoint(Camera.main.transform.position);
