using System;
using System.Collections.Generic;
using UltraDES;

namespace PlanningDES;

/// <summary>Models the duration between a triggering event and one of its scheduled end events.</summary>
public interface IDurationModel
{
    /// <summary>Draws one duration using the supplied random stream.</summary>
    float Sample(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration, Random rng);

    /// <summary>Returns the mean duration without consuming random numbers.</summary>
    float ExpectedDuration(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration);
}

/// <summary>Uses the nominal duration unchanged.</summary>
public sealed class DeterministicDurationModel : IDurationModel
{
    /// <inheritdoc/>
    public float Sample(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration, Random rng) => nominalDuration;

    /// <inheritdoc/>
    public float ExpectedDuration(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration) => nominalDuration;
}

/// <summary>Samples uniformly around the nominal duration and replaces negative draws with zero.</summary>
public sealed class UniformDurationModel : IDurationModel
{
    private readonly double _width;

    /// <summary>Sets the half-width as a nonnegative fraction of the nominal duration.</summary>
    public UniformDurationModel(float relativeHalfWidth = 0.2f)
    {
        if (!float.IsFinite(relativeHalfWidth) || relativeHalfWidth < 0)
            throw new ArgumentOutOfRangeException(nameof(relativeHalfWidth));
        _width = relativeHalfWidth;
    }

    /// <inheritdoc/>
    public float Sample(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration, Random rng) =>
        (float)Math.Max(0, nominalDuration * (1 + _width * (2 * rng.NextDouble() - 1)));

    /// <inheritdoc/>
    public float ExpectedDuration(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration)
    {
        // Integrate only the positive part of the uniform density when the interval crosses zero.
        if (_width <= 1 || nominalDuration == 0) return Math.Max(0, nominalDuration);
        var range = 2 * Math.Abs(nominalDuration) * _width;
        var upper = nominalDuration + range / 2;
        return (float)(upper * upper / (2 * range));
    }
}

/// <summary>Samples a normal duration centered on the nominal value, conditioned on the specified factor interval.</summary>
public sealed class TruncatedNormalDurationModel : IDurationModel
{
    private readonly double _sigma, _lower, _upper, _peak, _mean;

    /// <summary>Sets the relative standard deviation and nonnegative bounds, in multiples of the nominal duration.</summary>
    public TruncatedNormalDurationModel(float coefficientOfVariation = 0.15f, float minFactor = 0.2f, float maxFactor = 3.0f)
    {
        if (!float.IsFinite(coefficientOfVariation) || coefficientOfVariation < 0)
            throw new ArgumentOutOfRangeException(nameof(coefficientOfVariation));
        if (!float.IsFinite(minFactor) || minFactor < 0) throw new ArgumentOutOfRangeException(nameof(minFactor));
        if (!float.IsFinite(maxFactor) || maxFactor < minFactor) throw new ArgumentOutOfRangeException(nameof(maxFactor));

        _sigma = coefficientOfVariation;
        _peak = Math.Clamp(1d, minFactor, maxFactor);
        // Ignore density below exp(-50) of the peak, even for intervals far out in a tail.
        var radius = Math.Sqrt((_peak - 1) * (_peak - 1) + 100 * _sigma * _sigma);
        _lower = Math.Max(minFactor, 1 - radius);
        _upper = Math.Min(maxFactor, 1 + radius);
        _mean = _sigma == 0 || _lower >= _upper ? _peak : MeanFactor();
    }

    /// <inheritdoc/>
    public float Sample(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration, Random rng)
    {
        if (_sigma == 0 || _lower >= _upper || nominalDuration == 0) return (float)(nominalDuration * _peak);

        // Rejection from a uniform proposal avoids waiting for rare Box-Muller draws in narrow or distant intervals.
        if (_upper - _lower < _sigma || Math.Abs(_peak - 1) > _sigma)
        {
            double factor;
            do factor = _lower + rng.NextDouble() * (_upper - _lower);
            while (rng.NextDouble() > RelativeDensity(factor));
            return (float)(nominalDuration * factor);
        }

        while (true)
        {
            var z = Math.Sqrt(-2 * Math.Log(1 - rng.NextDouble())) * Math.Cos(Math.Tau * rng.NextDouble());
            var factor = 1 + _sigma * z;
            if (factor >= _lower && factor <= _upper) return (float)(nominalDuration * factor);
        }
    }

    /// <inheritdoc/>
    public float ExpectedDuration(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration) =>
        (float)(nominalDuration * _mean);

    private double RelativeDensity(double factor) =>
        Math.Exp(-0.5 * (factor - _peak) * (factor + _peak - 2) / (_sigma * _sigma));

    private double MeanFactor()
    {
        // Integrate the first moment and mass together once, using Simpson's rule.
        const int intervals = 512;
        double mass = 0, moment = 0;
        for (int i = 0; i <= intervals; i++)
        {
            var factor = _lower + (_upper - _lower) * i / intervals;
            var weight = i == 0 || i == intervals ? 1 : i % 2 == 0 ? 2 : 4;
            var density = weight * RelativeDensity(factor);
            mass += density;
            moment += factor * density;
        }
        return moment / mass;
    }
}

/// <summary>Samples a triangular distribution with lower, most likely and upper duration factors.</summary>
public sealed class TriangularDurationModel : IDurationModel
{
    private readonly double _min, _mode, _max;

    /// <summary>Sets nonnegative factors in ascending order; equal factors are permitted.</summary>
    public TriangularDurationModel(float minFactor = 0.7f, float modeFactor = 1.0f, float maxFactor = 1.5f)
    {
        if (!float.IsFinite(minFactor) || minFactor < 0) throw new ArgumentOutOfRangeException(nameof(minFactor));
        if (!float.IsFinite(modeFactor) || modeFactor < minFactor) throw new ArgumentOutOfRangeException(nameof(modeFactor));
        if (!float.IsFinite(maxFactor) || maxFactor < modeFactor) throw new ArgumentOutOfRangeException(nameof(maxFactor));
        (_min, _mode, _max) = (minFactor, modeFactor, maxFactor);
    }

    /// <inheritdoc/>
    public float Sample(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration, Random rng)
    {
        var u = rng.NextDouble();
        var range = _max - _min;
        var factor = u * range < _mode - _min
            ? _min + Math.Sqrt(u * range * (_mode - _min))
            : _max - Math.Sqrt((1 - u) * range * (_max - _mode));
        return (float)(nominalDuration * factor);
    }

    /// <inheritdoc/>
    public float ExpectedDuration(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration) =>
        (float)(nominalDuration * (_min + _mode + _max) / 3);
}

/// <summary>Adds an exponential delay to a fixed fraction of the nominal duration, preserving its mean.</summary>
public sealed class ExponentialDurationModel : IDurationModel
{
    private readonly double _shift;

    /// <summary>Sets the fixed fraction, from zero (pure exponential) to one (deterministic).</summary>
    public ExponentialDurationModel(float shiftFactor = 0.5f)
    {
        if (!float.IsFinite(shiftFactor) || shiftFactor < 0 || shiftFactor > 1)
            throw new ArgumentOutOfRangeException(nameof(shiftFactor));
        _shift = shiftFactor;
    }

    /// <inheritdoc/>
    public float Sample(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration, Random rng) =>
        (float)(nominalDuration * (_shift - (1 - _shift) * Math.Log(1 - rng.NextDouble())));

    /// <inheritdoc/>
    public float ExpectedDuration(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration) => nominalDuration;
}

/// <summary>Chooses a duration model by start event, using a fallback for unmapped events.</summary>
public sealed class EventSpecificDurationModel : IDurationModel
{
    private readonly IDurationModel _defaultModel;
    private readonly Dictionary<AbstractEvent, IDurationModel> _models;

    /// <summary>Creates a snapshot of the per-event overrides and the fallback model.</summary>
    public EventSpecificDurationModel(IDurationModel defaultModel, IDictionary<AbstractEvent, IDurationModel> perStartEventModels)
    {
        _defaultModel = defaultModel ?? throw new ArgumentNullException(nameof(defaultModel));
        _models = new Dictionary<AbstractEvent, IDurationModel>(perStartEventModels);
    }

    /// <inheritdoc/>
    public float Sample(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration, Random rng) =>
        _models.GetValueOrDefault(startEvent, _defaultModel).Sample(startEvent, endEvent, nominalDuration, rng);

    /// <inheritdoc/>
    public float ExpectedDuration(AbstractEvent startEvent, AbstractEvent endEvent, float nominalDuration) =>
        _models.GetValueOrDefault(startEvent, _defaultModel).ExpectedDuration(startEvent, endEvent, nominalDuration);
}
