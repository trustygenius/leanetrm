using System.Numerics;

namespace OpenEtrm.Shared.Calculation;

public delegate T GraphEvaluator<T>(int node,GraphInputs<T> inputs,CancellationToken cancellation) where T:notnull;

// A stack-scoped reader cannot escape evaluation. The plan, not the last executed
// branch, is the complete dependency contract used for invalidation.
public readonly ref struct GraphInputs<T> where T:notnull
{
    private readonly GraphSession<T> session;
    private readonly int node;
    private readonly CancellationToken cancellation;
    internal GraphInputs(GraphSession<T> session,int node,CancellationToken cancellation)
    {this.session=session;this.node=node;this.cancellation=cancellation;}
    public T Get(int dependency)
    {
        cancellation.ThrowIfCancellationRequested();
        if(!session.Plan.Declares(node,dependency))
            throw new CalculationException("graph_dependency","A calculation requested an undeclared dependency.");
        return session.ReadPrepared(dependency,cancellation);
    }
}

// ReusedReads counts parent accesses, not distinct nodes. The affected counts
// describe an overlay or advanced frame's reverse traversal. Memo-page hits are
// already completed values and are not counted as parent reads.
public readonly record struct GraphWork(long EvaluatedNodes,long ReusedReads,int AffectedNodes,long TraversedAffectedEdges,long EvaluatedWork=0);

public sealed class GraphSession<T> where T:notnull
{
    public const int MaximumDepth=64;
    private const int SparseAffectedLimit=64;
    private readonly GraphEvaluator<T> evaluator;
    private readonly Func<T,T,T> add;
    private readonly Action<int,T>? validate;
    private readonly GraphSession<T>? parent;
    private readonly GraphSession<T>[] layers;
    private readonly Dictionary<int,T>? offsets;
    private readonly int affectedCount;
    // Compact inline sparse overlay state (non-null iff parent != null and affectedCount <= 64).
    // Broad layers (> 64 affected) and base frames keep all sparse arrays null and use pages.
    private readonly int[]? sparseAffected;
    private T[]? sparseValues;
    private ulong sparseComputedMask;
    private readonly ulong sparseShiftedMask;
    private readonly T[]? sparseOffsets;
    private readonly ulong sparseOffsetMask;
    private readonly long traversedEdges;
    private readonly MemoPage?[]?[]? pages;
    private readonly object gate=new();
    private long evaluated,reused;
    private long evaluatedWork;
    private readonly long[]? workWeights;
    private bool evaluating;
    private Frame[]? frames;
    public DependencyPlan Plan{get;}
    public int Depth=>layers.Length;
    public GraphWork Work
    {get{lock(gate)return new(evaluated,reused,affectedCount,traversedEdges,evaluatedWork);}}

    // The owner binds deterministic operators, exact context and numerical policy.
    // Values must themselves be immutable; this container does not clone T.
    public GraphSession(DependencyPlan plan,GraphEvaluator<T> evaluator,Func<T,T,T> add,Action<int,T>? validate=null,IReadOnlyList<long>? workWeights=null)
    {
        ArgumentNullException.ThrowIfNull(plan);ArgumentNullException.ThrowIfNull(evaluator);ArgumentNullException.ThrowIfNull(add);
        Plan=plan;this.evaluator=evaluator;this.add=add;this.validate=validate;layers=[];
        if(workWeights is not null)
        {
            if(workWeights.Count!=plan.NodeCount)throw new CalculationException("graph_work","Supply one nonnegative work weight per node.");
            this.workWeights=new long[plan.NodeCount];long total=0;
            for(var node=0;node<plan.NodeCount;node++)
            {
                var weight=workWeights[node];
                if(weight<0||weight>long.MaxValue-total)throw new CalculationException("graph_work","Node work weights must have a nonnegative bounded total.");
                this.workWeights[node]=weight;total+=weight;
            }
        }
        pages=NewTable(plan);
    }
    // A new immutable input frame, never a scenario layer. The owner has admitted
    // its complete inputs and declares every operator whose bound inputs changed.
    // Completed memo pages are shared copy-on-write; no earlier frame is retained.
    public GraphSession<T> Advance(GraphEvaluator<T> next,IReadOnlyCollection<int> changed,CancellationToken cancellation=default,Action<int,T>? nextValidation=null)
    {
        ArgumentNullException.ThrowIfNull(next);ArgumentNullException.ThrowIfNull(changed);
        cancellation.ThrowIfCancellationRequested();
        if(Depth!=0)throw new CalculationException("graph_frame","Advance an admitted base frame, never a scenario overlay.");
        var (dirty,edges)=Affected(changed,cancellation);
        var result=new GraphSession<T>(Plan,next,add,nextValidation??validate,dirty,edges,workWeights);
        while(!Monitor.TryEnter(gate,25))cancellation.ThrowIfCancellationRequested();
        try
        {
            var srcPages=pages!;var dstPages=result.pages!;
            for(var i=0;i<srcPages.Length;i++)
            {
                cancellation.ThrowIfCancellationRequested();
                if(srcPages[i] is not {} chunk)continue;
                foreach(var page in chunk)if(page is not null)page.Shared=true;
                dstPages[i]=(MemoPage?[])chunk.Clone();
            }
            foreach(var node in dirty)
            {
                cancellation.ThrowIfCancellationRequested();
                if(result.Page(node) is null)continue;
                result.Writable(node).Clear(node&255);
            }
        }
        finally{Monitor.Exit(gate);}
        return result;
    }
    private (HashSet<int> Nodes,long Edges) Affected(IEnumerable<int> changed,CancellationToken cancellation)
        =>Affected(Plan,changed,cancellation);
    private static (HashSet<int> Nodes,long Edges) Affected(DependencyPlan plan,IEnumerable<int> changed,CancellationToken cancellation)
    {
        var dirty=new HashSet<int>();var pending=new Queue<int>();long edges=0;
        foreach(var node in changed)
        {cancellation.ThrowIfCancellationRequested();plan.RequireNode(node);if(dirty.Add(node))pending.Enqueue(node);}
        while(pending.TryDequeue(out var node))
            foreach(var dependent in plan.Dependents(node))
            {cancellation.ThrowIfCancellationRequested();edges++;if(dirty.Add(dependent))pending.Enqueue(dependent);}
        return (dirty,edges);
    }
    // The owner qualifies the semantic correspondence between independently
    // compiled layouts. Cached results remain memoized calculations, never new
    // input nodes. A permutation copies completed results once, without ancestry.
    public GraphSession<T> Rebind(DependencyPlan nextPlan,GraphEvaluator<T> next,IReadOnlyList<int> previousNodes,
        IReadOnlyCollection<int> changed,CancellationToken cancellation=default,Action<int,T>? nextValidation=null)
    {
        cancellation.ThrowIfCancellationRequested();
        if(Depth!=0||previousNodes.Count!=nextPlan.NodeCount||nextPlan.NodeCount!=Plan.NodeCount)
            throw new CalculationException("graph_frame","Rebind a qualified base frame with a complete slot correspondence.");
        var seen=new HashSet<int>();
        foreach(var prior in previousNodes)
        {cancellation.ThrowIfCancellationRequested();Plan.RequireNode(prior);if(!seen.Add(prior))throw new CalculationException("graph_frame","Frame slots must correspond uniquely.");}
        var (dirty,edges)=Affected(nextPlan,changed,cancellation);
        var mappedWeights=workWeights is null?null:previousNodes.Select(node=>workWeights[node]).ToArray();
        var result=new GraphSession<T>(nextPlan,next,add,nextValidation??validate,dirty,edges,mappedWeights);
        while(!Monitor.TryEnter(gate,25))cancellation.ThrowIfCancellationRequested();
        try
        {
            for(var node=0;node<nextPlan.NodeCount;node++)
            {cancellation.ThrowIfCancellationRequested();if(!dirty.Contains(node)&&TryValue(previousNodes[node],out var value))result.Writable(node).Set(node&255,value);}
        }
        finally{Monitor.Exit(gate);}
        return result;
    }
    // Broad scenario overlay constructor (> SparseAffectedLimit affected nodes).
    private GraphSession(GraphSession<T> parent,Dictionary<int,T> offsets,MemoPage?[]?[] pages,int affectedCount,long traversedEdges)
    {
        this.parent=parent;Plan=parent.Plan;evaluator=parent.evaluator;add=parent.add;validate=parent.validate;
        this.offsets=offsets;this.pages=pages;this.affectedCount=affectedCount;this.traversedEdges=traversedEdges;
        workWeights=parent.workWeights;
        layers=new GraphSession<T>[parent.Depth+1];parent.layers.CopyTo(layers,0);layers[^1]=this;
        // Only a recomputed node that some layer shifts needs the layer walk.
        foreach(var layer in layers)
        {
            if(layer.sparseAffected is not null)
            {
                var bits=layer.sparseOffsetMask;
                while(bits!=0)
                {
                    var idx=BitOperations.TrailingZeroCount(bits);
                    bits&=bits-1;
                    var node=layer.sparseAffected[idx];
                    if(Page(node) is {} page&&page.Affected(node&255))page.Shift(node&255);
                }
            }
            else if(layer.offsets is not null)
            {
                foreach(var node in layer.offsets.Keys)
                    if(Page(node) is {} page&&page.Affected(node&255))page.Shift(node&255);
            }
        }
    }
    // Compact inline sparse overlay constructor (1..SparseAffectedLimit affected nodes).
    // Avoids MemoPage table, 256-node page chunks, and Dictionary allocations entirely.
    private GraphSession(GraphSession<T> parent,int[] sparseAffected,T[] sparseOffsets,ulong sparseOffsetMask,long traversedEdges)
    {
        this.parent=parent;Plan=parent.Plan;evaluator=parent.evaluator;add=parent.add;validate=parent.validate;
        this.sparseAffected=sparseAffected;this.sparseOffsets=sparseOffsets;this.sparseOffsetMask=sparseOffsetMask;
        affectedCount=sparseAffected.Length;this.traversedEdges=traversedEdges;
        workWeights=parent.workWeights;
        layers=new GraphSession<T>[parent.Depth+1];parent.layers.CopyTo(layers,0);layers[^1]=this;
        var shiftedMask=sparseOffsetMask;
        for(var i=0;i<layers.Length-1;i++)
        {
            var layer=layers[i];
            if(layer.sparseAffected is not null)
            {
                var bits=layer.sparseOffsetMask;
                while(bits!=0)
                {
                    var idx=BitOperations.TrailingZeroCount(bits);
                    bits&=bits-1;
                    var slot=FindSparseSlot(sparseAffected,layer.sparseAffected[idx]);
                    if(slot>=0)shiftedMask|=1UL<<slot;
                }
            }
            else if(layer.offsets is not null)
            {
                if(sparseAffected.Length<layer.offsets.Count)
                {
                    for(var slot=0;slot<sparseAffected.Length;slot++)
                        if(layer.offsets.ContainsKey(sparseAffected[slot]))
                            shiftedMask|=1UL<<slot;
                }
                else
                {
                    foreach(var node in layer.offsets.Keys)
                    {
                        var slot=FindSparseSlot(sparseAffected,node);
                        if(slot>=0)shiftedMask|=1UL<<slot;
                    }
                }
            }
        }
        sparseShiftedMask=shiftedMask;
    }
    private GraphSession(DependencyPlan plan,GraphEvaluator<T> next,Func<T,T,T> add,Action<int,T>? validate,HashSet<int> dirty,long edges,IReadOnlyList<long>? workWeights)
        :this(plan,next,add,validate,workWeights){affectedCount=dirty.Count;traversedEdges=edges;}
    public GraphSession<T> WithOffset(int node,T offset,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        if(Depth>=MaximumDepth)throw new CalculationException("graph_depth","A calculation supports at most 64 nested scenario layers.");
        Plan.RequireNode(node);
        if(offset is null)throw new CalculationException("graph_offset","Each node requires one non-null typed offset.");
        Span<int> inputNodes=stackalloc int[1];
        inputNodes[0]=node;
        return CreateOverlayFromSparseInputs(inputNodes,[offset],1,cancellation);
    }
    public GraphSession<T> WithOffsets(IReadOnlyDictionary<int,T> changes,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        if(Depth>=MaximumDepth)throw new CalculationException("graph_depth","A calculation supports at most 64 nested scenario layers.");
        if(changes is null||changes.Count<=0)throw new CalculationException("graph_offset","Supply explicit additive node offsets.");
        if(changes.Count<=SparseAffectedLimit)
        {
            Span<int> inputNodes=stackalloc int[SparseAffectedLimit];
            var inputOffsets=new T[changes.Count];
            var inputCount=0;
            Dictionary<int,T>? spilled=null;
            foreach(var (node,offset) in changes)
            {
                cancellation.ThrowIfCancellationRequested();Plan.RequireNode(node);
                if(offset is null)throw new CalculationException("graph_offset","Each node requires one non-null typed offset.");
                if(spilled is not null)
                {
                    if(!spilled.TryAdd(node,offset))throw new CalculationException("graph_offset","Each node requires one non-null typed offset.");
                    continue;
                }
                for(var i=0;i<inputCount;i++)
                    if(inputNodes[i]==node)throw new CalculationException("graph_offset","Each node requires one non-null typed offset.");
                if(inputCount==SparseAffectedLimit)
                {
                    spilled=new Dictionary<int,T>(SparseAffectedLimit+1);
                    for(var i=0;i<inputCount;i++)spilled.Add(inputNodes[i],inputOffsets[i]);
                    spilled.Add(node,offset);
                    continue;
                }
                if(inputCount==inputOffsets.Length)Array.Resize(ref inputOffsets,Math.Min(SparseAffectedLimit,Math.Max(4,inputOffsets.Length*2)));
                inputNodes[inputCount]=node;
                inputOffsets[inputCount]=offset;
                inputCount++;
            }
            if(spilled is not null)return CreateBroadOverlay(spilled,cancellation);
            if(inputCount==0)throw new CalculationException("graph_offset","Supply explicit additive node offsets.");
            return CreateOverlayFromSparseInputs(inputNodes,inputOffsets,inputCount,cancellation);
        }
        var captured=new Dictionary<int,T>(changes.Count);
        foreach(var (node,offset) in changes)
        {
            cancellation.ThrowIfCancellationRequested();Plan.RequireNode(node);
            if(offset is null||!captured.TryAdd(node,offset))
                throw new CalculationException("graph_offset","Each node requires one non-null typed offset.");
        }
        if(captured.Count==0)throw new CalculationException("graph_offset","Supply explicit additive node offsets.");
        return CreateBroadOverlay(captured,cancellation);
    }
    private GraphSession<T> CreateOverlayFromSparseInputs(ReadOnlySpan<int> inputNodes,T[] inputOffsets,int inputCount,CancellationToken cancellation)
    {
        Span<int> sparseBuf=stackalloc int[SparseAffectedLimit];
        for(var i=0;i<inputCount;i++)sparseBuf[i]=inputNodes[i];
        var affected=inputCount;
        var head=0;
        long edges=0;
        MemoPage?[]?[]? marks=null;
        Queue<int>? pending=null;
        while(head<affected)
        {
            var node=sparseBuf[head++];
            var dependents=Plan.Dependents(node);
            for(var j=0;j<dependents.Length;j++)
            {
                cancellation.ThrowIfCancellationRequested();edges++;
                var dependent=dependents[j];
                var seen=false;
                for(var k=0;k<affected;k++)
                    if(sparseBuf[k]==dependent){seen=true;break;}
                if(seen)continue;
                if(affected<SparseAffectedLimit){sparseBuf[affected++]=dependent;continue;}
                marks=NewTable(Plan);
                pending=new Queue<int>(SparseAffectedLimit+1);
                for(var k=0;k<affected;k++)Mark(marks,sparseBuf[k]);
                for(var k=head;k<affected;k++)pending.Enqueue(sparseBuf[k]);
                Mark(marks,dependent);affected++;pending.Enqueue(dependent);
                for(var r=j+1;r<dependents.Length;r++)
                {
                    cancellation.ThrowIfCancellationRequested();edges++;
                    var rem=dependents[r];
                    if(Mark(marks,rem)){affected++;pending.Enqueue(rem);}
                }
                break;
            }
            if(marks is not null)break;
        }
        if(marks is not null)
        {
            while(pending!.TryDequeue(out var node))
                foreach(var dependent in Plan.Dependents(node))
                {
                    cancellation.ThrowIfCancellationRequested();edges++;
                    if(Mark(marks,dependent)){affected++;pending.Enqueue(dependent);}
                }
            var captured=new Dictionary<int,T>(inputCount);
            for(var i=0;i<inputCount;i++)captured.Add(inputNodes[i],inputOffsets[i]);
            return new(this,captured,marks,affected,edges);
        }
        var sparse=sparseBuf[..affected].ToArray();
        if(affected>1)Array.Sort(sparse);
        ulong offsetMask=0;
        T[] packedOffsets;
        if(inputCount==1)
        {
            var slot=FindSparseSlot(sparse,inputNodes[0]);
            offsetMask=1UL<<slot;
            packedOffsets=inputOffsets.Length==1?inputOffsets:[inputOffsets[0]];
        }
        else
        {
            Span<int> slots=stackalloc int[inputCount];
            for(var i=0;i<inputCount;i++)
            {
                var slot=FindSparseSlot(sparse,inputNodes[i]);
                slots[i]=slot;
                offsetMask|=1UL<<slot;
            }
            packedOffsets=new T[inputCount];
            for(var i=0;i<inputCount;i++)
            {
                var rank=BitOperations.PopCount(offsetMask&((1UL<<slots[i])-1));
                packedOffsets[rank]=inputOffsets[i];
            }
        }
        return new(this,sparse,packedOffsets,offsetMask,edges);
    }
    private GraphSession<T> CreateBroadOverlay(Dictionary<int,T> captured,CancellationToken cancellation)
    {
        var marks=NewTable(Plan);var pending=new Queue<int>(captured.Count);var affected=0;long edges=0;
        foreach(var node in captured.Keys)
        {
            cancellation.ThrowIfCancellationRequested();
            if(Mark(marks,node)){affected++;pending.Enqueue(node);}
        }
        while(pending.TryDequeue(out var node))
            foreach(var dependent in Plan.Dependents(node))
            {
                cancellation.ThrowIfCancellationRequested();edges++;
                if(Mark(marks,dependent)){affected++;pending.Enqueue(dependent);}
            }
        return new(this,captured,marks,affected,edges);
    }
    // Appends every distinct node marked affected on any overlay layer between
    // ancestor (exclusive) and this session (inclusive) into destination (without
    // deduplicating against items already present in destination). Returns false
    // when ancestor is not on this session's parent chain.
    public bool TryCollectAffectedNodesSince(GraphSession<T> ancestor,List<int> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if(ReferenceEquals(this,ancestor))return true;
        if(parent is null||ancestor is null)return false;
        if(ReferenceEquals(parent,ancestor))
        {
            AppendLayerAffected(destination);
            return true;
        }
        var current=this;
        while(current is not null&&!ReferenceEquals(current,ancestor))current=current.parent;
        if(!ReferenceEquals(current,ancestor))return false;
        var seen=new HashSet<int>();
        var scratch=new List<int>();
        for(current=this;current is not null&&!ReferenceEquals(current,ancestor);current=current.parent)
        {
            scratch.Clear();
            current.AppendLayerAffected(scratch);
            foreach(var node in scratch)if(seen.Add(node))destination.Add(node);
        }
        return true;
    }
    private void AppendLayerAffected(List<int> destination)
    {
        if(sparseAffected is not null)
        {
            destination.AddRange(sparseAffected);
            return;
        }
        if(pages is null)return;
        for(var chunkIndex=0;chunkIndex<pages.Length;chunkIndex++)
        {
            if(pages[chunkIndex] is not {} chunk)continue;
            var chunkBase=chunkIndex<<16;
            for(var pageIndex=0;pageIndex<chunk.Length;pageIndex++)
                if(chunk[pageIndex] is {} page)
                    page.AppendAffected(chunkBase|(pageIndex<<8),destination);
        }
    }
    public T Get(int node,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();Plan.RequireNode(node);Frame[]? rented=null;
        // One owner populates each session. Lock ordering is child -> parent;
        // independent siblings compute locally and safely share a lazy parent.
        while(!Monitor.TryEnter(gate,25))cancellation.ThrowIfCancellationRequested();
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if(evaluating)throw new CalculationException("graph_dependency","Use the supplied dependency reader during calculation.");
            if(TryValue(node,out var value))return value;
            if(Inherits(node))return ReadParent(node,cancellation);
            // Shallow graphs evaluate on a stackalloc buffer with zero heap allocation;
            // deeper DAGs spill to a reusable Frame[] that leaves the session while in use.
            Span<Frame> inlineStack=stackalloc Frame[8];
            Span<Frame> stack=inlineStack;
            var depth=0;stack[depth++]=new(node,0);
            while(depth>0)
            {
                cancellation.ThrowIfCancellationRequested();
                var frame=stack[depth-1];var dependencies=Plan.Dependencies(frame.Node);
                if(frame.Next<dependencies.Length)
                {
                    var dependency=dependencies[frame.Next];stack[depth-1]=new(frame.Node,frame.Next+1);
                    if(TryValue(dependency,out _))continue;
                    if(Inherits(dependency)){ReadParent(dependency,cancellation);continue;}
                    if(depth==stack.Length)
                    {
                        if(rented is null)
                        {
                            rented=frames??new Frame[16];frames=null;
                            if(rented.Length<=depth)Array.Resize(ref rented,(int)Math.Min(2L*depth,Array.MaxLength));
                            inlineStack[..depth].CopyTo(rented);
                        }
                        else Array.Resize(ref rented,(int)Math.Min(2L*depth,Array.MaxLength));
                        stack=rented;
                    }
                    stack[depth++]=new(dependency,0);continue;
                }
                evaluating=true;
                try
                {
                    value=evaluator(frame.Node,new(this,frame.Node,cancellation),cancellation);
                    if(value is null)throw new CalculationException("graph_value","A calculation returned no value.");
                    // Apply every inherited output offset after recomputation.
                    // A child input change must not discard a parent's derived shift.
                    if(IsShifted(frame.Node))
                    foreach(var layer in layers)
                        if(layer.TryGetOffset(frame.Node,out var offset))
                        {
                            cancellation.ThrowIfCancellationRequested();value=add(value,offset);
                            if(value is null)throw new CalculationException("graph_value","An additive operator returned no value.");
                        }
                    // A consumer's declared domain applies to the effective
                    // value, including inherited overlays, before any dependent
                    // may consume or reuse it.
                    validate?.Invoke(frame.Node,value);
                    cancellation.ThrowIfCancellationRequested();
                    SetValue(frame.Node,value);
                    evaluated++;
                    evaluatedWork+=workWeights?[frame.Node]??0;
                }
                finally{evaluating=false;}
                depth--;
            }
            return ReadPrepared(node,cancellation);
        }
        finally{if(rented is {Length:<=RetainedFrames})frames=rented;Monitor.Exit(gate);}
    }
    private readonly record struct Frame(int Node,int Next);
    private const int RetainedFrames=4096;
    private static int FindSparseSlot(int[] nodes,int node)
    {
        if(nodes.Length<=8)
        {
            for(var i=0;i<nodes.Length;i++)
                if(nodes[i]==node)return i;
            return -1;
        }
        return Array.BinarySearch(nodes,node);
    }
    private bool TryGetOffset(int node,out T offset)
    {
        if(sparseAffected is not null)
        {
            var slot=FindSparseSlot(sparseAffected,node);
            if(slot>=0&&(sparseOffsetMask&(1UL<<slot))!=0)
            {
                offset=sparseOffsets![BitOperations.PopCount(sparseOffsetMask&((1UL<<slot)-1))];
                return true;
            }
            offset=default!;return false;
        }
        if(offsets is not null&&offsets.TryGetValue(node,out offset!))return true;
        offset=default!;return false;
    }
    private bool IsShifted(int node)
    {
        if(layers.Length==0)return false;
        if(sparseAffected is not null)
        {
            var slot=FindSparseSlot(sparseAffected,node);
            return slot>=0&&(sparseShiftedMask&(1UL<<slot))!=0;
        }
        return Page(node)!.Shifted(node&255);
    }
    private bool Inherits(int node)
    {
        if(parent is null)return false;
        if(sparseAffected is not null)return FindSparseSlot(sparseAffected,node)<0;
        return !(Page(node) is {} page&&page.Affected(node&255));
    }
    private bool TryValue(int node,out T value)
    {
        if(sparseAffected is not null)
        {
            var slot=FindSparseSlot(sparseAffected,node);
            if(slot>=0&&(sparseComputedMask&(1UL<<slot))!=0){value=sparseValues![slot];return true;}
            value=default!;return false;
        }
        if(Page(node) is {} page&&page.TryGet(node&255,out value))return true;
        value=default!;return false;
    }
    private void SetValue(int node,T value)
    {
        if(sparseAffected is not null)
        {
            var slot=FindSparseSlot(sparseAffected,node);
            (sparseValues??=new T[sparseAffected.Length])[slot]=value;
            sparseComputedMask|=1UL<<slot;
            return;
        }
        Writable(node).Set(node&255,value);
    }
    private MemoPage Writable(int node)
    {
        var chunk=pages![node>>16]??=new MemoPage?[256];ref var page=ref chunk[(node>>8)&255];
        if(page is null)page=new();
        else if(page.Shared)page=page.Copy();
        return page;
    }
    // Two levels keep the table itself sparse: 256 pages per chunk, 256 nodes
    // per page. Neither a base frame nor a scenario pays for untouched blocks.
    private static MemoPage?[]?[] NewTable(DependencyPlan plan)=>new MemoPage?[(int)((plan.NodeCount+65535L)>>16)][];
    private MemoPage? Page(int node)=>pages![node>>16]?[(node>>8)&255];
    private static bool Mark(MemoPage?[]?[] table,int node)=>
        ((table[node>>16]??=new MemoPage?[256])[(node>>8)&255]??=new()).Mark(node&255);
    private sealed class MemoPage
    {
        private T[]? values;
        private readonly ulong[] completed=new ulong[4];
        // Scenario pages only: the reverse closure of the layer's offsets, and
        // its recomputed nodes that some layer shifts. Only base-frame pages
        // are ever shared, so Copy leaves these out.
        private ulong[]? affected,shifted;
        public bool Shared;
        public bool TryGet(int index,out T value)
        {if((completed[index>>6]&(1UL<<(index&63)))!=0){value=values![index];return true;}value=default!;return false;}
        public void Set(int index,T value){(values??=new T[256])[index]=value;completed[index>>6]|=1UL<<(index&63);}
        public void Clear(int index){if(values is not null)values[index]=default!;completed[index>>6]&=~(1UL<<(index&63));}
        public MemoPage Copy(){var copy=new MemoPage{values=(T[]?)values?.Clone()};completed.CopyTo(copy.completed,0);return copy;}
        public bool Mark(int index)
        {
            affected??=new ulong[4];var bit=1UL<<(index&63);
            if((affected[index>>6]&bit)!=0)return false;
            affected[index>>6]|=bit;return true;
        }
        public bool Affected(int index)=>affected is not null&&(affected[index>>6]&(1UL<<(index&63)))!=0;
        public void AppendAffected(int pageBase,List<int> destination)
        {
            if(affected is null)return;
            for(var word=0;word<4;word++)
            {
                var bits=affected[word];
                var wordBase=pageBase|(word<<6);
                while(bits!=0)
                {
                    destination.Add(wordBase|BitOperations.TrailingZeroCount(bits));
                    bits&=bits-1;
                }
            }
        }
        public void Shift(int index)=>(shifted??=new ulong[4])[index>>6]|=1UL<<(index&63);
        public bool Shifted(int index)=>shifted is not null&&(shifted[index>>6]&(1UL<<(index&63)))!=0;
    }
    private T ReadParent(int node,CancellationToken cancellation)
    {var value=parent!.Get(node,cancellation);reused++;return value;}
    internal T ReadPrepared(int node,CancellationToken cancellation)
    {
        if(TryValue(node,out var value))return value;
        if(Inherits(node))return ReadParent(node,cancellation);
        throw new CalculationException("graph_dependency","A declared dependency was not evaluated before its consumer.");
    }
}
