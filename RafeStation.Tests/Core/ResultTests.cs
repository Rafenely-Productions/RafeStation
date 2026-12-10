using RafeStation.Core.Common;

namespace RafeStation.Tests.Core;

public sealed class ResultTests
{
    [Fact]
    public void Success_ShouldSetIsSuccessTrueAndNullError()
    {
        var result = Result.Success();

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Null(result.Error);
    }

    [Fact]
    public void Failure_ShouldSetIsFailureTrueAndPreserveError()
    {
        var result = Result.Failure("Session not found.");

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Equal("Session not found.", result.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Failure_WithEmptyError_ShouldThrowArgumentException(string? error)
    {
        Assert.Throws<ArgumentException>(() => Result.Failure(error!));
    }

    [Fact]
    public void GenericSuccess_ShouldExposeValueAndTryGetValueTrue()
    {
        var result = Result<int>.Success(42);

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Null(result.Error);
        Assert.Equal(42, result.Value);
        Assert.True(result.TryGetValue(out var value));
        Assert.Equal(42, value);
    }

    [Fact]
    public void GenericFailure_ShouldThrowWhenReadingValueAndReturnFalseFromTryGetValue()
    {
        var result = Result<string>.Failure("Runtime unavailable.");

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Equal("Runtime unavailable.", result.Error);
        Assert.False(result.TryGetValue(out var value));
        Assert.Null(value);

        var ex = Assert.Throws<InvalidOperationException>(() => _ = result.Value);
        Assert.Contains("Runtime unavailable.", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void GenericFailure_WithEmptyError_ShouldThrowArgumentException(string? error)
    {
        Assert.Throws<ArgumentException>(() => Result<string>.Failure(error!));
    }

    [Fact]
    public void StaticGenericHelpers_ShouldCreateTypedResults()
    {
        var ok = Result.Success("ready");
        var fail = Result.Failure<string>("boom");

        Assert.True(ok.IsSuccess);
        Assert.Equal("ready", ok.Value);

        Assert.True(fail.IsFailure);
        Assert.Equal("boom", fail.Error);
    }
}
