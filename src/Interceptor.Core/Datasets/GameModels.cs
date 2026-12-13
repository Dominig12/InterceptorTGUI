namespace Interceptor.Core.Datasets;

// Rendered board contains both fixed and active blocks; ghost pixels are not represented.
// No hidden game engine state, player identifiers, or score submission capability.
public sealed record TetrisDisplay(string[]? Board,string? NextPiece,int? Score,int? Level,int? Lines,
    bool? Paused,bool? GameOver);
public sealed record TetrisReading(int? PersonalBest,int? HighScore,bool? CooldownReady,TetrisDisplay? Display);
public sealed record ProblemWire(int Id,string Color);
public sealed record ProblemTask(string? Question,double[]? Sequence,string? Hint,ProblemWire[]? Pairs);
public sealed record ProblemComputerReading(string? Screen,string? CurrentGame,string? Difficulty,
    string? RewardType,int? Charges,int? MaxCharges,string? LastResult,int? LastPoints,string? LastMessage,
    ProblemTask? Task);
