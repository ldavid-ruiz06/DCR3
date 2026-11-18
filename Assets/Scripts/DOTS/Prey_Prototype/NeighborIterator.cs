using Unity.Collections;
using Unity.Mathematics;

namespace DCR2
{
    //===================================================================================
    //Neighbour query
    //===================================================================================

    //Anything that wants to react to neighbours implements Visit(). The grid calls it once per fish found in the visited
    //cells, and the visitor does its own distance test. So every method can call visit without defining it again.
    public interface INeighborVisitor
    {
        void Visit(int other);
    }

    //Wraps the universal grid so the jobs that consume it never name NativeParallelMultiHashMap. If the backing structure
    //is ever revisited, this struct and SpatialGridSystem's build job are the only things that change.
    //
    //Note :: It takes a visitor instead of handing out indices through MoveNext(). A MoveNext() state machine can't keep the
    //r == 1 path as a literal -1..1 loop, and that literal loop is what lets Burst unroll it.
    public struct NeighborIterator
    {
        [ReadOnly] NativeParallelMultiHashMap<int3, int> hashMap;
        float cellSize;
        float cullMargin;

        public NeighborIterator(NativeParallelMultiHashMap<int3, int> hashMap, float cellSize)
        {
            this.hashMap = hashMap;
            this.cellSize = cellSize;
            cullMargin = cellSize * 1e-3f;
        }

        //The one place a position becomes a cell. The build job and the query both use it, so they can't disagree.
        //math.floor before the cast is not optional: (int3) truncates toward zero, so x = -0.5 and x = +0.5 would both land
        //in cell 0 and never see each other across the boundary.
        public static int3 CellOf(float3 position, float cellSize)
        {
            return (int3)math.floor(position / cellSize);
        }

        //Visits every fish in the cells whose ring (how many cells away from the fish's own cell, on the furthest axis) is
        //between minRing and maxRing. maxRing is the species' precomputed r; cullRadiusSq is its squared reach.
        public void ForEach<TVisitor>(float3 position, int minRing, int maxRing, float cullRadiusSq, ref TVisitor visitor)
            where TVisitor : struct, INeighborVisitor
        {
            int3 baseCell = CellOf(position, cellSize);

            //Fast path, r == 1 (most species): the old hardcoded 3x3x3 loop. Literal bounds, so Burst unrolls it.
            //No cell cull on this path, to keep it straight-line code.
            if (minRing == 0 && maxRing == 1)
            {
                for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                for (int z = -1; z <= 1; z++)
                {
                    VisitCell(baseCell + new int3(x, y, z), ref visitor);
                }
                return;
            }

            //General path, r >= 2: a -r..r stencil with the cell cull
            for (int x = -maxRing; x <= maxRing; x++)
            for (int y = -maxRing; y <= maxRing; y++)
            for (int z = -maxRing; z <= maxRing; z++)
            {
                int3 offset = new int3(x, y, z);

                //Rings inside minRing were already visited by an earlier call (the two-phase scan)
                if (math.cmax(math.abs(offset)) < minRing) continue;

                int3 cell = baseCell + offset;

                //Cell cull: the closest point of the cell's box to the fish. If even that is out of reach, nothing in the
                //cell can be in range, so this can't skip a valid neighbour. The cube over-covers its sphere by ~1.9x, so
                //this drops roughly a third to a half of the cells.
                //Source: Ericson, Real-Time Collision Detection, ch. 5 (ClosestPtPointAABB / SqDistPointAABB)
                float3 cellMin = (float3)cell * cellSize - cullMargin;
                float3 closest = math.clamp(position, cellMin, cellMin + cellSize + 2f * cullMargin);
                if (math.lengthsq(closest - position) > cullRadiusSq) continue;

                VisitCell(cell, ref visitor);
            }
        }

        void VisitCell<TVisitor>(int3 cell, ref TVisitor visitor) where TVisitor : struct, INeighborVisitor
        {
            //Check if anything is on the cell. If not, move on
            if (!hashMap.TryGetFirstValue(cell, out int other, out var it)) return;

            //Hand every fish in the cell to the visitor until no more neighbours are found
            do
            {
                visitor.Visit(other);
            } while (hashMap.TryGetNextValue(out other, ref it));
        }
    }
}
