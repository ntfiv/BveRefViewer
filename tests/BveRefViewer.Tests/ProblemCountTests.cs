using System;
using System.Linq;
using Xunit;

namespace BveRefViewer.Tests
{
    /// <summary>
    /// RefNode.CountProblems: 配下の問題の数を1回の走査で数える。ノードごとに配下をたどって数えた値と同じになること、
    /// 深いツリーでも再帰しないで数えられること。
    /// </summary>
    public class ProblemCountTests
    {
        [Fact]
        public void SameAsCountingEachNode()
        {
            var rnd = new Random(1);
            var root = new RefNode { FullPath = "root", Exists = true };
            var all = new System.Collections.Generic.List<RefNode> { root };
            for (int i = 0; i < 3000; i++)
            {
                var parent = all[rnd.Next(all.Count)];
                var n = parent.AddChild(new RefNode { FullPath = "n" + i, Exists = rnd.Next(10) != 0 });
                if (rnd.Next(15) == 0) n.Warnings.Add("警告");
                all.Add(n);
            }
            RefNode.CountProblems(root);
            foreach (var n in all)
                Assert.Equal(n.DescendantsAndSelf().Skip(1).Count(d => d.HasProblem), n.ProblemsBelow);
        }

        [Fact]
        public void DeepTree_NoStackOverflow()
        {
            var root = new RefNode { FullPath = "root", Exists = true };
            var cur = root;
            for (int i = 0; i < 20000; i++) cur = cur.AddChild(new RefNode { FullPath = "d" + i, Exists = true });
            cur.AddChild(new RefNode { FullPath = "missing", Exists = false });
            RefNode.CountProblems(root);
            Assert.Equal(1, root.ProblemsBelow);
            Assert.Equal(1, cur.ProblemsBelow);
        }

        [Fact]
        public void NotCounted_FallsBackToWalking()
        {
            var root = new RefNode { FullPath = "root", Exists = true };
            root.AddChild(new RefNode { FullPath = "a", Exists = false });
            Assert.Equal(-1, root.ProblemsBelow);
            Assert.Equal(1, root.ProblemsBelowOrCount());
        }
    }
}
