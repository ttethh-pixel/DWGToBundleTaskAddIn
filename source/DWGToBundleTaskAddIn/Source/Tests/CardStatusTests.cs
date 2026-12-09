using System;
using DWGToBundleTaskAddIn;
using EPDM.Interop.epdm;

internal static class CardStatusTests
{
    static int count;
    static void Check(bool ok, string name) { if(!ok) throw new Exception(name); count++; Console.WriteLine("PASS card " + name); }
    static void Fails(FakeVault vault, string name)
    {
        try { SourcePdfStatus.MarkRejected(vault,42,7,"pdf"); }
        catch(InvalidOperationException) { Check(true,name); return; }
        throw new Exception("Unexpected card success: " + name);
    }
    public static int Run()
    {
        foreach (object setting in new object[] { null, DBNull.Value, "", "  " })
        {
            string name = Cfg.StatusVariable(setting);
            Check(name == "", "empty status setting stays disabled");
            SourcePdfStatus.MarkAccepted(null,42,7,name);
            SourcePdfStatus.MarkRejected(null,42,7,name);
        }
        Check(Cfg.StatusVariable(" pdf ")=="pdf","existing configured status retained");
        var v=new FakeVault(); SourcePdfStatus.MarkRejected(v,42,7,"pdf");
        Check(v.WrittenFile==42 && v.WrittenVar==9 && (string)v.WrittenValue=="0","writes 0 on original ID");
        Check(v.WrittenFlags==(int)EdmBatchFlags.EdmBatch_AllConfigs,"all configurations");
        Check(v.Verified==2 && v.Closed,"read back and close");
        v=new FakeVault{MissingFile=true}; Fails(v,"missing original"); Check(!v.Committed,"missing original no write");
        v=new FakeVault{MissingVar=true}; Fails(v,"missing pdf variable");
        v=new FakeVault{Flags=0}; Fails(v,"versioned variable rejected"); Check(!v.Committed,"no implicit checkout");
        v=new FakeVault{Locked=true}; Fails(v,"checked out original rejected");
        v=new FakeVault{CommitErrors=1}; Fails(v,"PDM commit error");
        v=new FakeVault{ReturnedValue=1}; Fails(v,"readback differs"); Check(v.Closed,"reader closed on failure");
        v=new FakeVault{ReadFound=false}; Fails(v,"missing card value");
        v=new FakeVault{ThrowOnCommit=true}; Fails(v,"permission error");
        v=new FakeVault{ReturnedValue="1"};
        SourcePdfStatus.MarkAccepted(v,42,7,"pdf");
        Check((string)v.WrittenValue=="1" && v.Verified==2,"accepted value verified");
        Check(Cfg.ReadTransitionId(null)==0 && Cfg.ReadTransitionId("  ")==0 && Cfg.ReadTransitionId(DBNull.Value)==0, "missing ID disables transition");
        Check(Cfg.ReadTransitionId(" 125 ")==125, "read numeric ID");
        bool rejected=false;
        try { Cfg.ReadTransitionId("pdf ок"); } catch (ArgumentException) { rejected=true; }
        Check(rejected, "transition name cannot substitute for ID");
        Check(!Cfg.HasLegacyScript(null, DBNull.Value) && !Cfg.HasLegacyScript("", " "), "built-in tasks migrate automatically");
        Check(Cfg.HasLegacyScript("custom.bat", "") && Cfg.HasLegacyScript("", "@echo off"), "legacy overrides require confirmation");
        var target = new WorkflowState { ID = 2, Name = "Готово" };
        var edge = new WorkflowTransition { ID = 125, ToState = target, Permitted = true };
        v = new FakeVault { CurrentState = new WorkflowState { ID = 1, Name = "В работе", Outgoing = edge } };
        SourceWorkflowTransition.Perform(v, 42, 7, 0, "");
        Check(v.LastTransition == 0, "no configured ID does not change state");
        rejected = false;
        try { SourceWorkflowTransition.Perform(v, 42, 7, 126, ""); } catch (InvalidOperationException) { rejected = true; }
        Check(rejected && v.LastTransition == 0, "ID absent from current state's outgoing transitions is not run");
        edge.Permitted = false;
        rejected = false;
        try { SourceWorkflowTransition.Perform(v, 42, 7, 125, ""); } catch (UnauthorizedAccessException) { rejected = true; }
        Check(rejected && v.LastTransition == 0, "PDM transition permission is respected");
        edge.Permitted = true;
        SourceWorkflowTransition.Perform(v, 42, 7, 125, "");
        Check(v.LastTransition == 125 && v.CurrentState.ID == 2, "configured transition runs from a differently named state");
        return count;
    }
}
// Minimal test doubles for control flow only; production compilation uses the real EPDM interop DLL.
namespace EPDM.Interop.epdm
{
    enum EdmObjectType { EdmObject_File } enum EdmUtility { EdmUtil_BatchUpdate }
    [Flags] enum EdmVariableFlags { EdmVar_VerFreeUpdateAll=4, EdmVar_VerFreeUpdateLatest=8 }
    [Flags] enum EdmBatchFlags { EdmBatch_AllConfigs=1 }
    struct EdmBatchError2 { public int mlErrorCode; }
    interface IEdmVault11 { void GetErrorString(int code,out string name,out string description); object GetObject(EdmObjectType type,int id); object CreateUtility(EdmUtility type); }
    interface IEdmVariableMgr5 { Variable GetVariable(string name); }
    class Variable { public int ID=9; public int Flags=8; }
    interface IEdmFile5
    {
        bool IsLocked { get; }
        IEdmState5 CurrentState { get; }
        void Refresh();
        void ChangeState(ref object state, int folder, string comment, int hwnd, int flags);
        IEdmStrLst5 GetConfigurations(ref object version);
        object GetEnumeratorVariable();
    }
    interface IEdmFile13 { void ChangeState3(ref object state, ref object transition, int folder, string comment, int hwnd, int flags, string password); }
    enum EdmStateFlags { EdmState_Simple }
    interface IEdmPos5 { bool IsNull { get; } }
    interface IEdmState5
    {
        int ID { get; }
        string Name { get; }
        IEdmPos5 GetFirstTransitionPosition(bool outgoing);
        object GetNextTransition(IEdmPos5 position);
    }
    interface IEdmTransition5
    {
        int ID { get; }
        string Name { get; }
        int ToStateID { get; }
        IEdmState5 ToState { get; }
        bool CheckPermission();
    }
    class WorkflowState : IEdmState5
    {
        public int ID { get; set; }
        public string Name { get; set; }
        public WorkflowTransition Outgoing;
        private sealed class Cursor : IEdmPos5 { public bool IsNull { get; set; } }
        public IEdmPos5 GetFirstTransitionPosition(bool outgoing) { return new Cursor { IsNull = !outgoing || Outgoing == null }; }
        public object GetNextTransition(IEdmPos5 position) { ((Cursor)position).IsNull = true; return Outgoing; }
    }
    class WorkflowTransition : IEdmTransition5
    {
        public int ID { get; set; }
        public string Name { get { return "PDF готов"; } }
        public int ToStateID { get { return ToState.ID; } }
        public IEdmState5 ToState { get; set; }
        public bool Permitted;
        public bool CheckPermission() { return Permitted; }
    }
    interface IEdmStrLst5 { Position GetHeadPosition(); string GetNext(Position pos); }
    class Position { public int Index; public bool IsNull { get {return Index>=2;} } }
    interface IEdmBatchUpdate2 { void SetVar(int file,int variable,ref object value,string config,int flags); int CommitUpdate(out EdmBatchError2[] errors,object cb); }
    interface IEdmEnumeratorVariable10 { bool GetVar2(string variable,string config,int folder,out object value); void CloseFile(bool flush); }
    class FakeVault : IEdmVault11, IEdmVariableMgr5, IEdmFile5, IEdmFile13, IEdmBatchUpdate2, IEdmEnumeratorVariable10, IEdmStrLst5
    {
        public bool MissingFile,MissingVar,Locked,Committed,Closed,ThrowOnCommit; public bool ReadFound=true;
        public int Flags=8,CommitErrors,WrittenFile,WrittenVar,WrittenFlags,Verified; public object WrittenValue,ReturnedValue=0;
        public void GetErrorString(int code,out string name,out string description) {name="";description="Отказ в доступе";}
        public object GetObject(EdmObjectType type,int id) {if(id!=42) throw new Exception("wrong source"); return MissingFile?null:this;}
        public object CreateUtility(EdmUtility type) {return this;}
        public Variable GetVariable(string name) {if(name!="pdf") throw new Exception("wrong variable"); return MissingVar?null:new Variable{Flags=Flags};}
        public bool IsLocked {get{return Locked;}}
        public IEdmState5 CurrentState { get; set; }
        public int LastTransition;
        public void Refresh() { }
        public void ChangeState(ref object state, int folder, string comment, int hwnd, int flags) { throw new NotSupportedException(); }
        public void ChangeState3(ref object state, ref object transition, int folder, string comment, int hwnd, int flags, string password)
        {
            var edge = ((WorkflowState)CurrentState).Outgoing;
            if ((int)transition != edge.ID || (int)state != edge.ToStateID || folder != 7)
                throw new InvalidOperationException("Unexpected PDM transition");
            LastTransition = (int)transition;
            CurrentState = edge.ToState;
        }
        public IEdmStrLst5 GetConfigurations(ref object version) {return this;}
        public object GetEnumeratorVariable() {return this;}
        public Position GetHeadPosition() {return new Position();}
        public string GetNext(Position pos) {return pos.Index++==0?"Model":"Лист_1";}
        public void SetVar(int file,int variable,ref object value,string config,int flags) {WrittenFile=file;WrittenVar=variable;WrittenValue=value;WrittenFlags=flags;}
        public int CommitUpdate(out EdmBatchError2[] errors,object cb) {if(ThrowOnCommit) throw new InvalidOperationException("Denied");Committed=true;errors=new EdmBatchError2[CommitErrors];return CommitErrors;}
        public bool GetVar2(string variable,string config,int folder,out object value) {if(folder!=7) throw new Exception("wrong folder"); Verified++;value=ReturnedValue;return ReadFound;}
        public void CloseFile(bool flush) {Closed=true;}
    }
}
