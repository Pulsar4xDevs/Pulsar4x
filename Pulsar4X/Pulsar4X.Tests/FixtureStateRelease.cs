using System;
using System.Reflection;
using NUnit.Framework;
using NUnit.Framework.Interfaces;

[assembly: Pulsar4X.Tests.FixtureStateRelease]

namespace Pulsar4X.Tests;

/// <summary>
/// NUnit keeps every fixture object until the whole run ends, and most fixtures hold a game in a field, so a full run grew past
/// 8 GB. When the first test of the next fixture starts, this clears the instance fields of the fixture before it. Tests run one at
/// a time, so nothing else is using them.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class FixtureStateReleaseAttribute : Attribute, ITestAction
{
    object? _last;

    public ActionTargets Targets => ActionTargets.Test;

    public void BeforeTest(ITest test)
    {
        if (_last != null && !ReferenceEquals(_last, test.Fixture))
            for (var type = _last.GetType(); type != typeof(object); type = type.BaseType!)
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (!field.FieldType.IsValueType)
                        field.SetValue(_last, null);
        _last = test.Fixture;
    }

    public void AfterTest(ITest test) { }
}
