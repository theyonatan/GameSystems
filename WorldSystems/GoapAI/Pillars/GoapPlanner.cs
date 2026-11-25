using System.Collections.Generic;
using UnityEngine;

public interface IGoapPlanner
{
    ActionPlan Plan(HashSet<AgentAction> agentActions, HashSet<AgentGoal> goals, AgentGoal mostRecentGoal = null);
}

public class GoapPlanner : IGoapPlanner
{
    private readonly bool _logAgent;
    private readonly SearchWorkspace _workspace = new();
    private bool _workspaceInUse;

    public GoapPlanner(bool logAgent=false)
    {
        _logAgent = logAgent;
    }

    public ActionPlan Plan(HashSet<AgentAction> agentActions, HashSet<AgentGoal> goals, AgentGoal mostRecentGoal = null)
    {
        // Belief callbacks may recursively ask this planner for another plan.
        bool ownsWorkspace = !_workspaceInUse;
        var workspace = ownsWorkspace ? _workspace : new SearchWorkspace();
        _workspaceInUse = true;
        try
        {
            return Plan(agentActions, goals, mostRecentGoal, workspace);
        }
        finally
        {
            workspace.Reset();
            if (ownsWorkspace) _workspaceInUse = false;
        }
    }

    private ActionPlan Plan(HashSet<AgentAction> agentActions, HashSet<AgentGoal> goals,
        AgentGoal mostRecentGoal, SearchWorkspace workspace)
    {
        // Evaluate beliefs in their original HashSet order before sorting.
        var orderedGoals = workspace.Goals;
        foreach (var goal in goals)
        {
            foreach (var belief in goal.DesiredEffects)
            {
                if (workspace.Evaluate(belief)) continue;
                orderedGoals.Add((goal, 0));
                break;
            }
        }
        for (int i = 0; i < orderedGoals.Count; ++i)
        {
            var goal = orderedGoals[i].goal;
            double priority = goal == mostRecentGoal ? goal.Priority - 0.01 : goal.Priority;
            int j = i - 1;
            while (j >= 0 && priority.CompareTo(orderedGoals[j].priority) > 0)
            {
                orderedGoals[j + 1] = orderedGoals[j];
                --j;
            }
            orderedGoals[j + 1] = (goal, priority);
        }

        var orderedActions = workspace.Actions;
        foreach (var action in agentActions) orderedActions.Add(action);
        for (int i = 1; i < orderedActions.Count; ++i)
        {
            var action = orderedActions[i];
            int j = i - 1;
            while (j >= 0 && action.Cost.CompareTo(orderedActions[j].Cost) < 0)
            {
                orderedActions[j + 1] = orderedActions[j];
                --j;
            }
            orderedActions[j + 1] = action;
        }
        workspace.EnsureActionCapacity();

        foreach (var item in orderedGoals)
        {
            var goal = item.goal;
            var goalNode = new SearchNode(null, goal.DesiredEffects, 0);
            if (FindPath(goalNode, workspace) && goalNode.BestChild != null)
            {
                var actionStack = new Stack<AgentAction>();
                for (var child = goalNode.BestChild; child != null; child = child.BestChild)
                    actionStack.Push(child.Action);
                return new ActionPlan(goal, actionStack);
            }
        }
        GoapLog("No plan found");
        return null;
    }

    private static bool FindPath(SearchNode parent, SearchWorkspace workspace)
    {
        var actions = workspace.Actions;
        var excluded = workspace.Excluded;
        var requiredEffects = parent.RequiredEffects;
        for (int actionIndex = 0; actionIndex < actions.Count; ++actionIndex)
        {
            if (excluded[actionIndex]) continue;
            var action = actions[actionIndex];

            requiredEffects.RemoveWhere(workspace.RemoveSatisfied);
            if (requiredEffects.Count == 0) return true;
            if (!requiredEffects.Overlaps(action.Effects)) continue;

            // Preserve HashSet cloning semantics, including the free-slot order
            // that affects later belief evaluation after ExceptWith/UnionWith.
            var pending = new HashSet<AgentBelief>(requiredEffects);
            pending.ExceptWith(action.Effects);
            pending.UnionWith(action.Preconditions);
            var node = new SearchNode(action, pending, parent.Cost + action.Cost);

            // Exclude the action on this branch without removing and shifting the list.
            excluded[actionIndex] = true;
            bool found;
            try { found = FindPath(node, workspace); }
            finally { excluded[actionIndex] = false; }
            if (found)
            {
                parent.Consider(node);
                pending.ExceptWith(node.Action.Preconditions);
            }

            if (pending.Count == 0) return true;
        }
        return parent.BestChild != null;
    }

    // Only the lowest-cost child is ever used; keep the first child on a cost tie.
    private sealed class SearchNode
    {
        public readonly AgentAction Action;
        public readonly HashSet<AgentBelief> RequiredEffects;
        public readonly float Cost;
        public SearchNode BestChild { get; private set; }

        public SearchNode(AgentAction action, HashSet<AgentBelief> effects, float cost)
        {
            Action = action;
            RequiredEffects = new HashSet<AgentBelief>(effects);
            Cost = cost;
        }

        public void Consider(SearchNode child)
        {
            if (BestChild == null || child.Cost.CompareTo(BestChild.Cost) < 0) BestChild = child;
        }
    }

    private sealed class SearchWorkspace
    {
        public readonly List<(AgentGoal goal, double priority)> Goals = new();
        public readonly List<AgentAction> Actions = new();
        public bool[] Excluded = System.Array.Empty<bool>();
        private Dictionary<AgentBelief, bool> _snapshot;
        public readonly System.Predicate<AgentBelief> RemoveSatisfied;

        public SearchWorkspace()
        {
            RemoveSatisfied = Evaluate;
        }

        public bool Evaluate(AgentBelief belief)
        {
            if (!belief.CacheDuringPlanning) return belief.Evaluate();
            var snapshot = _snapshot ??= new Dictionary<AgentBelief, bool>();
            if (snapshot.TryGetValue(belief, out var found)) return found;
            bool value = belief.Evaluate();
            snapshot.Add(belief, value);
            return value;
        }
        public void EnsureActionCapacity()
        {
            if (Excluded.Length < Actions.Count) Excluded = new bool[Actions.Count];
        }

        public void Reset()
        {
            Goals.Clear();
            Actions.Clear();
            _snapshot?.Clear();
        }
    }

    private void GoapLog(string radioMessage)
    {
        if (_logAgent)
            Debug.LogWarning(radioMessage);
    }
}

public class Node
{
    public AgentAction Action { get; }
    public HashSet<AgentBelief> RequiredEffects { get; }
    public List<Node> Leaves { get; }
    public float Cost { get; }

    public bool IsLeafDead => Leaves.Count == 0 && Action == null;

    public Node(AgentAction action, HashSet<AgentBelief> effects, float cost)
    {
        Action = action;
        RequiredEffects = new HashSet<AgentBelief>(effects);
        Leaves = new List<Node>();
        Cost = cost;
    }
}

// GOAP Planning Algorithm
public class ActionPlan
{
    public AgentGoal AgentGoal { get; }
    public Stack<AgentAction> Actions { get; }

    public ActionPlan(AgentGoal agentGoal, Stack<AgentAction> actions)
    {
        AgentGoal = agentGoal;
        Actions = actions;
    }
}
