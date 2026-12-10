using System.Diagnostics.CodeAnalysis;

namespace RafeStation.Core.Common;

/// <summary>
/// Represents the immutable outcome of an operation that succeeds or fails with an error message.
/// </summary>
public class Result
{
    /// <summary>
    /// Initializes a new instance of the <see cref="Result"/> class.
    /// </summary>
    /// <param name="isSuccess">Indicates whether the operation succeeded.</param>
    /// <param name="error">The error description when the operation failed; otherwise <see langword="null"/>.</param>
    protected Result(bool isSuccess, string? error)
    {
        if (isSuccess && error is not null)
        {
            throw new ArgumentException("A successful result cannot contain an error message.", nameof(error));
        }

        if (!isSuccess && string.IsNullOrWhiteSpace(error))
        {
            throw new ArgumentException("A failed result must specify a non-empty error message.", nameof(error));
        }

        IsSuccess = isSuccess;
        Error = error;
    }

    /// <summary>
    /// Gets a value indicating whether the operation succeeded.
    /// </summary>
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess { get; }

    /// <summary>
    /// Gets a value indicating whether the operation failed.
    /// </summary>
    [MemberNotNullWhen(true, nameof(Error))]
    public bool IsFailure => !IsSuccess;

    /// <summary>
    /// Gets the error description if the operation failed; otherwise <see langword="null"/>.
    /// </summary>
    public string? Error { get; }

    /// <summary>
    /// Creates a successful <see cref="Result"/>.
    /// </summary>
    public static Result Success() => new(true, null);

    /// <summary>
    /// Creates a failed <see cref="Result"/> with the specified error description.
    /// </summary>
    /// <param name="error">Non-empty description of the failure.</param>
    public static Result Failure(string error) => new(false, error);

    /// <summary>
    /// Creates a successful <see cref="Result{T}"/> containing the specified value.
    /// </summary>
    /// <typeparam name="T">Type of the result payload.</typeparam>
    /// <param name="value">Value produced by the operation.</param>
    public static Result<T> Success<T>(T value) => Result<T>.Success(value);

    /// <summary>
    /// Creates a failed <see cref="Result{T}"/> with the specified error description.
    /// </summary>
    /// <typeparam name="T">Type of the expected result payload.</typeparam>
    /// <param name="error">Non-empty description of the failure.</param>
    public static Result<T> Failure<T>(string error) => Result<T>.Failure(error);
}

/// <summary>
/// Represents the immutable outcome of an operation that produces a value of type <typeparamref name="T"/> on success.
/// </summary>
/// <typeparam name="T">Type of the value produced when the operation succeeds.</typeparam>
public sealed class Result<T> : Result
{
    private readonly T? _value;

    private Result(bool isSuccess, T? value, string? error)
        : base(isSuccess, error)
    {
        _value = value;
    }

    /// <summary>
    /// Gets the value produced by a successful operation.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when attempting to read <see cref="Value"/> on a failed result.</exception>
    public T Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"Cannot access {nameof(Value)} on a failed result. Error: {Error}");

    /// <summary>
    /// Attempts to retrieve the value if the result represents success.
    /// </summary>
    /// <param name="value">When this method returns <see langword="true"/>, contains the result value; otherwise the default value.</param>
    /// <returns><see langword="true"/> if the result succeeded; otherwise <see langword="false"/>.</returns>
    public bool TryGetValue([MaybeNullWhen(false)] out T value)
    {
        if (IsSuccess)
        {
            value = _value!;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Creates a successful <see cref="Result{T}"/> containing the specified value.
    /// </summary>
    /// <param name="value">Value produced by the operation.</param>
    public static Result<T> Success(T value) => new(true, value, null);

    /// <summary>
    /// Creates a failed <see cref="Result{T}"/> with the specified error description.
    /// </summary>
    /// <param name="error">Non-empty description of the failure.</param>
    public static new Result<T> Failure(string error) => new(false, default, error);
}
