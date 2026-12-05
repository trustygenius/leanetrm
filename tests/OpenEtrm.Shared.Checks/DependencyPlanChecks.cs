using OpenEtrm.Shared.Calculation;

internal static class DependencyPlanChecks
{
    public static int Run()
    {
        var count=0;
        void Check(string name,Action action){action();count++;Console.WriteLine("PASS connected graph: "+name);}
        void Equal<T>(T actual,T expected) where T:notnull
        {if(!actual.Equals(expected))throw new Exception($"Expected {expected}; got {actual}.");}
        void Reject(string code,Action action)
        {try{action();}catch(CalculationException e)when(e.Code==code){return;}throw new Exception("Expected "+code);}
        void Cancel(Action action)
        {try{action();}catch(OperationCanceledException){return;}throw new Exception("Expected cancellation.");}
        Check("cycles, duplicate edges and invalid node identities reject before execution",()=>
        {
            Reject("graph_plan",()=>DependencyPlan.Compile(-1,[]));
            Reject("graph_edge",()=>DependencyPlan.Compile(2,[new(0,2)]));
            Reject("graph_edge",()=>DependencyPlan.Compile(2,[new(1,0),new(1,0)]));
            Reject("graph_cycle",()=>DependencyPlan.Compile(2,[new(1,0),new(0,1)]));
            Reject("graph_cycle",()=>DependencyPlan.Compile(1,[new(0,0)]));
            Equal(DependencyPlan.Compile(0,[]).NodeCount,0);
        });
        Check("a shared diamond evaluates once and nested output offsets survive upstream changes",()=>
        {
            var plan=DependencyPlan.Compile(5,[new(2,0),new(2,1),new(3,2),new(4,2),new(4,3)]);
            var root=new GraphSession<long>(plan,(node,read,_)=>node switch
            {0=>2,1=>3,2=>read.Get(0)+read.Get(1),3=>read.Get(2)*read.Get(2),4=>read.Get(2)+read.Get(3),_=>throw new Exception()},checkedAdd);
            Equal(root.Get(4),30L);Equal(root.Work.EvaluatedNodes,5L);
            var outer=root.WithOffsets(new Dictionary<int,long>{{2,10}});
            Equal(outer.Get(4),240L);Equal(outer.Work.AffectedNodes,3);Equal(outer.Work.EvaluatedNodes,3L);
            var inner=outer.WithOffsets(new Dictionary<int,long>{{0,1}});
            Equal(inner.Get(4),272L); // (2+1+3+10) + (2+1+3+10)^2
            var sibling=outer.WithOffsets(new Dictionary<int,long>{{0,-1}});
            Equal(sibling.Get(4),210L);Equal(outer.Get(4),240L);Equal(root.Get(4),30L);
            Equal(inner.Get(4),272L);Equal(inner.Work.EvaluatedNodes,4L);
            Equal(inner.Work.TraversedAffectedEdges,4L);
        });
        Check("declared dependencies cover either nonlinear branch and undeclared reads fail",()=>
        {
            var plan=DependencyPlan.Compile(4,[new(3,0),new(3,1),new(3,2)]);
            var root=new GraphSession<long>(plan,(node,read,_)=>node switch
            {0=>-1,1=>4,2=>7,3=>read.Get(0)<0?read.Get(1)*read.Get(1):read.Get(2)*read.Get(2),_=>throw new Exception()},checkedAdd);
            Equal(root.Get(3),16L);Equal(root.WithOffsets(new Dictionary<int,long>{{0,2}}).Get(3),49L);
            var hidden=new GraphSession<long>(plan,(node,read,_)=>node==0?read.Get(1):0,checkedAdd);
            Reject("graph_dependency",()=>hidden.Get(0));
            Reject("graph_node",()=>root.Get(4));
            Reject("graph_offset",()=>root.WithOffsets(new Dictionary<int,long>()));
            Reject("graph_node",()=>root.WithOffsets(new Dictionary<int,long>{{4,1}}));
        });
        Check("deep execution and cycle checks use no recursive call stack",()=>
        {
            const int nodes=100_000;
            var plan=DependencyPlan.Compile(nodes,Enumerable.Range(1,nodes-1).Select(n=>new DependencyEdge(n,n-1)));
            var root=new GraphSession<long>(plan,(node,read,_)=>node==0?1:read.Get(node-1)+1,checkedAdd);
            Equal(root.Get(nodes-1),(long)nodes);Equal(root.Work.EvaluatedNodes,(long)nodes);
            var leaf=root.WithOffsets(new Dictionary<int,long>{{nodes-1,2}});
            Equal(leaf.Get(nodes-1),nodes+2L);Equal(leaf.Work.EvaluatedNodes,1L);Equal(leaf.Work.AffectedNodes,1);
        });
        Check("sparse child allocation does not scale with total plan size",()=>
        {
            var plan=DependencyPlan.Compile(1_000_000,[new(999_999,0)]);
            var root=new GraphSession<long>(plan,(node,read,_)=>node==999_999?read.Get(0)+1:1,checkedAdd);
            Equal(root.Get(999_999),2L);
            var before=GC.GetAllocatedBytesForCurrentThread();
            var child=root.WithOffsets(new Dictionary<int,long>{{0,1}});
            var allocated=GC.GetAllocatedBytesForCurrentThread()-before;
            if(allocated>100_000)throw new Exception($"A two-node change allocated {allocated} bytes.");
            Equal(child.Work.AffectedNodes,2);Equal(child.Work.TraversedAffectedEdges,1L);Equal(child.Get(999_999),3L);
        });
        Check("parallel cold siblings safely share their lazy parent",()=>
        {
            var calls=0;var plan=DependencyPlan.Compile(3,[new(2,0),new(2,1)]);
            var root=new GraphSession<long>(plan,(node,read,_)=>{Interlocked.Increment(ref calls);return node==2?read.Get(0)*read.Get(1):node+2;},checkedAdd);
            var children=Enumerable.Range(1,24).Select(n=>root.WithOffsets(new Dictionary<int,long>{{0,n}})).ToArray();
            Parallel.For(0,children.Length,n=>Equal(children[n].Get(2),(n+3L)*3));
            Equal(root.Get(2),6L);Equal(root.Work.EvaluatedNodes,3L);Equal(calls,51);
            Equal(children.Sum(c=>c.Work.EvaluatedNodes),48L);
        });
        Check("cancelled and failed evaluations cannot publish a cached value",()=>
        {
            using var cancellation=new CancellationTokenSource();var calls=0;
            var root=new GraphSession<long>(DependencyPlan.Compile(1,[]),(_,_,_)=>{calls++;if(calls==1)cancellation.Cancel();return 17;},checkedAdd);
            Cancel(()=>root.Get(0,cancellation.Token));Equal(root.Work.EvaluatedNodes,0L);
            Equal(root.Get(0),17L);Equal(calls,2);Equal(root.Work.EvaluatedNodes,1L);
            Cancel(()=>root.Get(0,cancellation.Token));
            Cancel(()=>root.WithOffsets(new Dictionary<int,long>{{0,1}},cancellation.Token));
            Cancel(()=>DependencyPlan.Compile(1,[],cancellation.Token));
            using var finishCancellation=new CancellationTokenSource();
            IEnumerable<DependencyEdge> CancelAtEnd()
            {finishCancellation.Cancel();yield break;}
            Cancel(()=>DependencyPlan.Compile(0,CancelAtEnd(),finishCancellation.Token));
            var failedCalls=0;
            var failed=new GraphSession<long>(DependencyPlan.Compile(1,[]),(_,_,_)=>++failedCalls==1?throw new InvalidOperationException("synthetic failure"):8,checkedAdd);
            try{failed.Get(0);throw new Exception("Expected failure.");}catch(InvalidOperationException){}
            Equal(failed.Get(0),8L);Equal(failed.Work.EvaluatedNodes,1L);
        });
        Check("offset mappings are copied and ancestry is explicitly bounded",()=>
        {
            var root=new GraphSession<long>(DependencyPlan.Compile(1,[]),(_,_,_)=>1,checkedAdd);
            var map=new Dictionary<int,long>{{0,2}};var child=root.WithOffsets(map);map[0]=100;
            Equal(child.Get(0),3L);
            for(var n=1;n<64;n++)child=child.WithOffsets(new Dictionary<int,long>{{0,1}});
            Equal(child.Depth,64);Equal(child.Get(0),66L);
            Reject("graph_depth",()=>child.WithOffsets(new Dictionary<int,long>{{0,1}}));Equal(root.Get(0),1L);
        });
        Check("new admitted frames invalidate a diamond once without changing pinned scenarios",()=>
        {
            var plan=DependencyPlan.Compile(5,[new(2,0),new(2,1),new(3,2),new(4,2),new(4,3)]);
            GraphEvaluator<long> Bind(long price,long multiplier)=>(node,read,_)=>node switch
            {0=>price,1=>multiplier,2=>read.Get(0)*read.Get(1),3=>read.Get(2)*read.Get(2),4=>read.Get(2)+read.Get(3),_=>throw new Exception()};
            var first=new GraphSession<long>(plan,Bind(2,3),checkedAdd);
            Equal(first.Get(4),42L);
            var pinned=first.WithOffsets(new Dictionary<int,long>{{0,1}});
            var next=first.Advance(Bind(4,3),[0]);
            Equal(next.Get(4),156L);Equal(next.Work.EvaluatedNodes,4L);
            Equal(first.Get(4),42L);Equal(pinned.Get(4),90L);
            var multiplier=next.Advance(Bind(4,2),[1]);
            Equal(multiplier.Get(4),72L);Equal(multiplier.Work.EvaluatedNodes,4L);
            // Advancement has no scenario ancestry and never accumulates old frames.
            for(var i=0;i<200;i++)multiplier=multiplier.Advance(Bind(4,2),[]);
            Equal(multiplier.Depth,0);Equal(multiplier.Get(4),72L);Equal(multiplier.Work.EvaluatedNodes,0L);
            Reject("graph_frame",()=>pinned.Advance(Bind(4,3),[0]));
        });
        Check("advancement retains only completed values and isolates subsequent cold writes",()=>
        {
            var plan=DependencyPlan.Compile(4,[new(2,0),new(3,1)]);
            var first=new GraphSession<long>(plan,(n,r,_)=>n<2?n+1:r.Get(n-2)*10,checkedAdd);
            Equal(first.Get(2),10L);
            var next=first.Advance((n,r,_)=>n<2?(n==0?3:2):r.Get(n-2)*10,[0]);
            Parallel.Invoke(()=>Equal(first.Get(3),20L),()=>Equal(next.Get(3),20L));
            Equal(first.Get(2),10L);Equal(next.Get(2),30L);
            Equal(next.Work.EvaluatedNodes,4L);
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();
            Cancel(()=>first.Advance((_,_,_)=>0,[0],cancelled.Token));
        });
        Check("frame memoization follows qualified slots when an independently compiled layout changes",()=>
        {
            var first=new GraphSession<long>(DependencyPlan.Compile(3,[new(2,0),new(2,1)]),(n,r,_)=>n<2?n+2:r.Get(0)*r.Get(1),checkedAdd);
            Equal(first.Get(2),6L);
            var reordered=DependencyPlan.Compile(3,[new(0,1),new(0,2)]);
            var next=first.Rebind(reordered,(n,r,_)=>n==0?r.Get(1)*r.Get(2):n==1?3:4,[2,1,0],[2]);
            Equal(next.Get(0),12L);Equal(next.Work.EvaluatedNodes,2L);Equal(first.Get(2),6L);
        });
        Check("frame advancement cancels while a prior evaluation owns the session",()=>
        {
            using var entered=new ManualResetEventSlim();using var waiting=new ManualResetEventSlim();using var release=new ManualResetEventSlim();using var cancellation=new CancellationTokenSource();
            var first=new GraphSession<long>(DependencyPlan.Compile(1,[]),(_,_,_)=>{entered.Set();release.Wait();return 2;},checkedAdd);
            var pricing=Task.Run(()=>first.Get(0));
            if(!entered.Wait(TimeSpan.FromSeconds(2)))throw new Exception("The synthetic evaluation did not enter.");
            try
            {
                var advancing=Task.Run(()=>first.Advance((_,_,_)=>3,new AnnouncedChanges(waiting.Set),cancellation.Token));
                if(!waiting.Wait(TimeSpan.FromSeconds(2)))throw new Exception("Frame advancement did not reach the occupied session.");
                cancellation.Cancel();
                try{advancing.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();throw new Exception("Expected cancellation.");}catch(OperationCanceledException){}
            }
            finally{release.Set();pricing.GetAwaiter().GetResult();}
            Equal(first.Get(0),2L);
        });
        Check("weighted vector work belongs to the evaluated session and excludes reused outputs",()=>
        {
            var plan=DependencyPlan.Compile(3,[new(1,0)]);long[] weights=[0,720,30];
            var root=new GraphSession<long>(plan,(n,r,_)=>n==1?r.Get(0)+1:2,checkedAdd,workWeights:weights);
            weights[1]=999;
            Equal(root.Get(1),3L);Equal(root.Work.EvaluatedWork,720L);
            Equal(root.Get(2),2L);Equal(root.Work.EvaluatedWork,750L);
            var child=root.WithOffsets(new Dictionary<int,long>{{0,1}});
            Equal(child.Get(1),4L);Equal(child.Get(2),2L);Equal(child.Work.EvaluatedWork,720L);
            Equal(root.Work.EvaluatedWork,750L);
            var next=root.Advance((n,r,_)=>n==1?r.Get(0)+1:5,[0]);
            Equal(next.Get(1),6L);Equal(next.Work.EvaluatedWork,720L);
            var reordered=root.Rebind(DependencyPlan.Compile(3,[new(0,1)]),(n,r,_)=>n==0?r.Get(1)+1:8,[1,0,2],[1]);
            Equal(reordered.Get(0),9L);Equal(reordered.Work.EvaluatedWork,720L);
            Reject("graph_work",()=>new GraphSession<long>(plan,(_,_,_)=>0,checkedAdd,workWeights:[1,-1,0]));
            Reject("graph_work",()=>new GraphSession<long>(plan,(_,_,_)=>0,checkedAdd,workWeights:[1]));
            Reject("graph_work",()=>new GraphSession<long>(plan,(_,_,_)=>0,checkedAdd,workWeights:[long.MaxValue,1,0]));
        });
        Check("adjacency is ascending for any declaration order and a repeated edge rejects wherever it appears",()=>
        {
            var plan=DependencyPlan.Compile(6,[new(5,3),new(4,0),new(5,1),new(4,2),new(5,0),new(3,0),new(5,2)]);
            Equal(string.Join(",",plan.Dependencies(5).ToArray()),"0,1,2,3");Equal(string.Join(",",plan.Dependencies(4).ToArray()),"0,2");
            Equal(string.Join(",",plan.Dependents(0).ToArray()),"3,4,5");Equal(string.Join(",",plan.Dependents(2).ToArray()),"4,5");
            Equal(plan.Dependencies(0).Length,0);Equal(plan.Dependents(5).Length,0);Equal(plan.EdgeCount,7);
            Reject("graph_edge",()=>DependencyPlan.Compile(4,[new(3,0),new(3,1),new(2,0),new(3,0)]));
        });
        Check("nested scenarios stay exact on both sides of every storage block boundary",()=>
        {
            int[] watched=[255,256,257,65_535,65_536,65_537];
            var plan=DependencyPlan.Compile(70_000,watched.Select(n=>new DependencyEdge(n,0)));
            var root=new GraphSession<long>(plan,(node,read,_)=>node==0?10:watched.Contains(node)?read.Get(0)+node:node,checkedAdd);
            long Shift(int node)=>node==256?1000:node==65_536?2000:0;
            foreach(var node in watched)Equal(root.Get(node),10L+node);
            var outer=root.WithOffsets(new Dictionary<int,long>{{256,1000},{65_536,2000}});
            var inner=outer.WithOffsets(new Dictionary<int,long>{{0,1}});
            foreach(var node in watched)Equal(inner.Get(node),11L+node+Shift(node));
            foreach(var node in watched)Equal(outer.Get(node),10L+node+Shift(node));
            foreach(var node in watched)Equal(root.Get(node),10L+node);
            Equal(outer.Work.AffectedNodes,2);Equal(outer.Work.EvaluatedNodes,2L);
            Equal(inner.Work.AffectedNodes,7);Equal(inner.Work.EvaluatedNodes,7L);
            Equal(inner.Get(300),300L);Equal(inner.Work.EvaluatedNodes,7L);
        });
        Check("a failed deep evaluation leaves nothing behind for the next read",()=>
        {
            const int nodes=10_000;var fail=true;
            var plan=DependencyPlan.Compile(nodes,Enumerable.Range(1,nodes-1).Select(n=>new DependencyEdge(n,n-1)));
            var root=new GraphSession<long>(plan,(node,read,_)=>node==0?(fail?throw new InvalidOperationException("synthetic failure"):1):read.Get(node-1)+1,checkedAdd);
            try{root.Get(nodes-1);throw new Exception("Expected the synthetic failure.");}catch(InvalidOperationException){}
            Equal(root.Work.EvaluatedNodes,0L);
            fail=false;Equal(root.Get(5),6L);Equal(root.Work.EvaluatedNodes,6L);
            Equal(root.Get(nodes-1),(long)nodes);Equal(root.Work.EvaluatedNodes,(long)nodes);
        });
        Check("repeated output reads do not allocate a stack per read",()=>
        {
            const int outputs=20_000;
            var plan=DependencyPlan.Compile(outputs+1,Enumerable.Range(1,outputs).Select(n=>new DependencyEdge(n,0)));
            var root=new GraphSession<long>(plan,(node,read,_)=>node==0?7:read.Get(0)+node,checkedAdd);
            Equal(root.Get(1),8L);
            var before=GC.GetAllocatedBytesForCurrentThread();
            long sum=0;for(var node=2;node<=outputs;node++)sum+=root.Get(node);
            var allocated=GC.GetAllocatedBytesForCurrentThread()-before;
            Equal(sum,7L*(outputs-1)+(long)outputs*(outputs+1)/2-1);
            if(allocated>1_000_000)throw new Exception($"{outputs-1} output reads allocated {allocated} bytes.");
        });
        Check("a broad scenario allocates by touched storage block, not per affected node",()=>
        {
            const int outputs=100_000;
            var plan=DependencyPlan.Compile(outputs+1,Enumerable.Range(1,outputs).Select(n=>new DependencyEdge(n,0)));
            var root=new GraphSession<long>(plan,(node,read,_)=>node==0?7:read.Get(0)+node,checkedAdd);
            var before=GC.GetAllocatedBytesForCurrentThread();
            var child=root.WithOffsets(new Dictionary<int,long>{{0,1}});
            long sum=0;for(var node=1;node<=outputs;node++)sum+=child.Get(node);
            var allocated=GC.GetAllocatedBytesForCurrentThread()-before;
            Equal(sum,8L*outputs+(long)outputs*(outputs+1)/2);
            Equal(child.Work.AffectedNodes,outputs+1);Equal(child.Work.EvaluatedNodes,outputs+1L);Equal(child.Work.TraversedAffectedEdges,(long)outputs);
            Equal(root.Work.EvaluatedNodes,0L);
            if(allocated>8_000_000)throw new Exception($"A {outputs}-output scenario allocated {allocated} bytes.");
        });
        Check("a nested read of a scenario during its own inherited read keeps both evaluations intact",()=>
        {
            var plan=DependencyPlan.Compile(3,[new(2,1)]);GraphSession<long>? child=null;
            var root=new GraphSession<long>(plan,(node,read,_)=>
            {
                if(node==1&&child is not null)child.Get(0);
                return node==2?read.Get(1)+200:node*100;
            },checkedAdd);
            child=root.WithOffsets(new Dictionary<int,long>{{0,5},{2,7}});
            Equal(child.Get(2),307L);Equal(child.Work.EvaluatedNodes,2L);
            Equal(child.Get(0),5L);Equal(root.Get(2),300L);Equal(root.Get(0),0L);
        });
        Check("TryCollectAffectedNodesSince enumerates sparse, multi-page and multi-layer closures exactly",()=>
        {
            // Broad fanout (>64 and crossing 256-node page boundary) plus sparse side branch
            var edges=new List<DependencyEdge>();
            for(var i=1;i<=300;i++)edges.Add(new(i,0));
            edges.Add(new(302,301));edges.Add(new(303,302));edges.Add(new(304,301));edges.Add(new(304,303));
            var plan=DependencyPlan.Compile(305,edges);
            var root=new GraphSession<long>(plan,(node,_,_)=>node,checkedAdd);
            var sparse=root.WithOffsets(new Dictionary<int,long>{{301,1}});
            var nested=sparse.WithOffsets(new Dictionary<int,long>{{302,2}});
            var broad=root.WithOffsets(new Dictionary<int,long>{{0,1}});
            var nodes=new List<int>();
            // Same session => true, empty
            if(!root.TryCollectAffectedNodesSince(root,nodes)||nodes.Count!=0)throw new Exception("Same session should report 0 affected nodes.");
            // Sparse direct child (<=64): {301, 302, 303, 304}
            if(!sparse.TryCollectAffectedNodesSince(root,nodes)||!nodes.Order().SequenceEqual([301,302,303,304]))
                throw new Exception("Sparse direct child affected nodes mismatch.");
            // Multi-layer descendant (deduplicated): {301, 302, 303, 304}
            nodes.Clear();
            if(!nested.TryCollectAffectedNodesSince(root,nodes)||!nodes.Order().SequenceEqual([301,302,303,304]))
                throw new Exception("Multi-layer descendant affected nodes mismatch.");
            // Broad direct child (>64, crosses 256-node page boundary): {0..300}
            nodes.Clear();
            if(!broad.TryCollectAffectedNodesSince(root,nodes)||nodes.Count!=301||!nodes.Order().SequenceEqual(Enumerable.Range(0,301)))
                throw new Exception("Broad multi-page affected nodes mismatch.");
            // Unrelated sibling & reversed ancestry => false
            nodes.Clear();
            if(sparse.TryCollectAffectedNodesSince(broad,nodes)||root.TryCollectAffectedNodesSince(sparse,nodes))
                throw new Exception("Non-ancestor session must return false.");
            // Null ancestor => false; null destination => ArgumentNullException
            if(sparse.TryCollectAffectedNodesSince(null!,nodes))throw new Exception("Null ancestor must return false.");
            var threwNull=false;
            try{_ = sparse.TryCollectAffectedNodesSince(root,null!);}catch(ArgumentNullException){threwNull=true;}
            if(!threwNull)throw new Exception("Null destination must throw ArgumentNullException.");

            // Exact SparseAffectedLimit transition: 64 (sparse int[]) vs 65 (MemoPage bitmask) + mixed broad->sparse layers
            var e64=Enumerable.Range(1,63).Select(i=>new DependencyEdge(i,0)).ToList(); // 64 affected total
            var p64=DependencyPlan.Compile(66,e64);
            var r64=new GraphSession<long>(p64,(n,_,_)=>n,checkedAdd);
            var c64=r64.WithOffsets(new Dictionary<int,long>{{0,1}});
            nodes.Clear();
            if(!c64.TryCollectAffectedNodesSince(r64,nodes)||nodes.Count!=64||!nodes.Order().SequenceEqual(Enumerable.Range(0,64)))
                throw new Exception("Exact SparseAffectedLimit=64 affected closure mismatch.");

            var e65=Enumerable.Range(1,64).Select(i=>new DependencyEdge(i,0)).ToList(); // 65 affected total (> SparseAffectedLimit)
            var p65=DependencyPlan.Compile(70,e65);
            var r65=new GraphSession<long>(p65,(n,_,_)=>n,checkedAdd);
            var broad65=r65.WithOffsets(new Dictionary<int,long>{{0,1}});
            var mixedChild=broad65.WithOffsets(new Dictionary<int,long>{{66,1}});
            nodes.Clear();
            if(!broad65.TryCollectAffectedNodesSince(r65,nodes)||nodes.Count!=65||!nodes.Order().SequenceEqual(Enumerable.Range(0,65)))
                throw new Exception("SparseAffectedLimit+1=65 bitmask closure mismatch.");
            nodes.Clear();
            if(!mixedChild.TryCollectAffectedNodesSince(r65,nodes)||nodes.Count!=66||!nodes.Order().SequenceEqual(Enumerable.Range(0,65).Append(66)))
                throw new Exception("Mixed broad+sparse multi-layer closure mismatch.");

            // Chunk boundary (>= 65,536 -> chunkIndex == 1) exercising (chunkIndex << 16) in MemoPage.AppendAffected
            const int chunkNodes=66_000;
            var chunkEdges=new List<DependencyEdge>(70);
            for(var i=1;i<=63;i++)chunkEdges.Add(new(i,0));
            chunkEdges.Add(new(65_535,0));
            chunkEdges.Add(new(65_536,0));
            chunkEdges.Add(new(65_791,0));
            chunkEdges.Add(new(65_792,0));
            chunkEdges.Add(new(65_999,0));
            var chunkPlan=DependencyPlan.Compile(chunkNodes,chunkEdges);
            var chunkRoot=new GraphSession<long>(chunkPlan,(n,_,_)=>n,checkedAdd);
            var chunkChild=chunkRoot.WithOffsets(new Dictionary<int,long>{{0,1}}); // 69 affected (>64), spanning chunk 0 and chunk 1
            nodes.Clear();
            var expectedChunk=Enumerable.Range(0,64).Concat([65_535,65_536,65_791,65_792,65_999]).ToArray();
            if(!chunkChild.TryCollectAffectedNodesSince(chunkRoot,nodes)||!nodes.Order().SequenceEqual(expectedChunk))
                throw new Exception("Multi-chunk (>=65536) MemoPage.AppendAffected bitmask enumeration mismatch.");
        });
        return count;
    }
    private static long checkedAdd(long left,long right)=>checked(left+right);
    private sealed class AnnouncedChanges(Action ready):IReadOnlyCollection<int>
    {
        public int Count=>1;
        public IEnumerator<int> GetEnumerator(){yield return 0;ready();}
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()=>GetEnumerator();
    }
}
