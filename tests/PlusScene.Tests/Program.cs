using Starward.Helpers;
static void Check(bool ok,string name) { if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name); }
Check(SceneMotionPolicy.EntranceGap(MotionMode.Full,true)==80,"Full information/action stagger");
Check(SceneMotionPolicy.EntranceGap(MotionMode.Light,true)==30,"Light shorter stagger");
Check(SceneMotionPolicy.EntranceGap(MotionMode.Off,true)==0&&SceneMotionPolicy.EntranceGap(MotionMode.Full,false)==0,"Off and system disable immediate");
Check(SceneMotionPolicy.Phase(true,true,true)==LaunchPhase.Running,"Actual running wins pending flags");
Check(SceneMotionPolicy.Phase(true,false,false)==LaunchPhase.Checking,"Actual check phase");
Check(SceneMotionPolicy.Phase(false,true,false)==LaunchPhase.Preparing,"Actual launch phase");
Check(SceneMotionPolicy.Phase(false,false,false)==LaunchPhase.Idle,"Failure/cancel restores idle");
var focus=new SceneFocusState();
var a=focus.Acquire();var b=focus.Acquire(); Check(focus.Focused&&focus.DialogFocused,"Dialogs focus background");
a.Dispose();Check(focus.Focused&&focus.DialogFocused,"Nested close keeps focus");b.Dispose();b.Dispose();Check(!focus.Focused&&!focus.DialogFocused,"Final close and duplicate release safe");
focus.PageFocused=true;using(var lease=focus.Acquire()){}Check(focus.Focused&&!focus.DialogFocused,"Content page remains focused without modal blur after dialog close");
focus.PageFocused=false;Check(!focus.Focused,"Return to launcher restores focus target");
