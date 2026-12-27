using Quercus;
using Xunit;

namespace Oak.UnitTests;

public sealed class LibraryDeleteFeedbackTests
{
    private static readonly Guid ProjectId = Guid.Parse("3f6b2a1c-1111-4222-8333-444455556666");
    private static LibraryRevision Head => new(ProjectId.ToString(), 7, 12);

    /// <summary>Only report an open project when a lease confirms it.</summary>
    [Fact]
    public void StateCodeIsCloseProjectOnlyWhenLeaseProbeConfirmsHeld()
    {
        Assert.Equal(LibraryDeleteFailure.Locked,
            LibraryDeleteFeedback.ClassifyFailure(LibraryDeleteFeedback.StateCode, () => WriterLeasePresence.Held));
        Assert.Equal(LibraryDeleteFailure.Stale,
            LibraryDeleteFeedback.ClassifyFailure(LibraryDeleteFeedback.StateCode, () => WriterLeasePresence.Absent));
        Assert.Equal(LibraryDeleteFailure.Failed,
            LibraryDeleteFeedback.ClassifyFailure(LibraryDeleteFeedback.StateCode, () => WriterLeasePresence.Unknown));
        Assert.Equal(LibraryDeleteFailure.Failed,
            LibraryDeleteFeedback.ClassifyFailure(LibraryDeleteFeedback.StateCode, () => throw new IOException("probe offline")));
    }

    /// <summary>Avoid lease queries for unrelated library errors.</summary>
    [Fact]
    public void NotFoundIsStaleAndNonStateCodesDoNotProbeLeases()
    {
        int probes = 0;
        // Simulate a lease probe.
        WriterLeasePresence Probe() { probes++; return WriterLeasePresence.Held; }

        Assert.Equal(LibraryDeleteFailure.Stale, LibraryDeleteFeedback.ClassifyFailure(LibraryDeleteFeedback.NotFoundCode, Probe));
        Assert.Equal(0, probes);
        foreach (int code in new[] { -100001, -100004, -100005, -100007, -99999 })
        {
            Assert.Equal(LibraryDeleteFailure.Failed, LibraryDeleteFeedback.ClassifyFailure(code, Probe));
            Assert.Equal(0, probes);
        }
    }

    /// <summary>Decode stable worker outcomes instead of exception messages.</summary>
    [Fact]
    public void ExitCodeProtocolMapsSpecificOutcomesWithoutUsingRawExceptionText()
    {
        Assert.Equal(2, LibraryDeleteFeedback.LockedExitCode);
        Assert.Equal(3, LibraryDeleteFeedback.StaleExitCode);
        Assert.Equal(1, LibraryDeleteFeedback.ExitCode(LibraryDeleteFailure.Failed));
        Assert.Equal(LibraryDeleteFeedback.LockedExitCode, LibraryDeleteFeedback.ExitCode(LibraryDeleteFailure.Locked));
        Assert.Equal(LibraryDeleteFeedback.StaleExitCode, LibraryDeleteFeedback.ExitCode(LibraryDeleteFailure.Stale));

        foreach (int exitCode in new[] { 0, 1, -1, 4 })
        {
            Assert.Null(LibraryDeleteFeedback.MessageForExitCode(exitCode, (_, _) =>
                throw new InvalidOperationException("Unmapped exit codes must not format a specific message")));
        }

        const string secretUri = "quercusdb+pg://user:topsecret@db.internal:5432/proj?sslmode=verify-full";
        var native = new LibraryOperationException(LibraryDeleteFeedback.StateCode,
            $"Library operation failed (-100002) at {secretUri} owner private-owner {ProjectId}");
        Assert.IsAssignableFrom<IOException>(native);
        Assert.Equal(LibraryDeleteFeedback.StateCode, native.Code);
        Assert.Equal("Library operation failed (-100002)", new LibraryOperationException(-100002,
            "Library operation failed (-100002)").Message);

        var lockedExit = LibraryDeleteFeedback.ExitCode(LibraryDeleteFeedback.ClassifyFailure(native.Code,
            () => WriterLeasePresence.Held));
        var staleExit = LibraryDeleteFeedback.ExitCode(LibraryDeleteFeedback.ClassifyFailure(native.Code,
            () => WriterLeasePresence.Absent));
        string lockedMessage = LibraryDeleteFeedback.MessageForExitCode(lockedExit, (zh, en) => zh + "\n" + en)!;
        string staleMessage = LibraryDeleteFeedback.MessageForExitCode(staleExit, (zh, en) => zh + "\n" + en)!;

        foreach (string message in new[] { lockedMessage, staleMessage })
        {
            Assert.DoesNotContain("topsecret", message);
            Assert.DoesNotContain("db.internal", message);
            Assert.DoesNotContain("quercusdb", message);
            Assert.DoesNotContain("postgres", message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("private-owner", message);
            Assert.DoesNotContain(ProjectId.ToString(), message);
            Assert.DoesNotContain("100002", message);
            Assert.DoesNotContain("Library operation failed", message);
            Assert.DoesNotContain("{", message);
        }
    }

    /// <summary>Distinguish close and refresh guidance in both languages.</summary>
    [Fact]
    public void MessagesProvideBothChineseAndEnglishCloseOrStaleGuidance()
    {
        string? lockedZh = null, lockedEn = null, staleZh = null, staleEn = null;
        LibraryDeleteFeedback.MessageForExitCode(LibraryDeleteFeedback.LockedExitCode, (zh, en) =>
        {
            lockedZh = zh; lockedEn = en; return zh;
        });
        LibraryDeleteFeedback.MessageForExitCode(LibraryDeleteFeedback.StaleExitCode, (zh, en) =>
        {
            staleZh = zh; staleEn = en; return en;
        });

        Assert.False(string.IsNullOrWhiteSpace(lockedZh));
        Assert.False(string.IsNullOrWhiteSpace(lockedEn));
        Assert.Contains("先关闭项目再删除", lockedZh);
        Assert.Contains("Close the project before deleting it", lockedEn);
        Assert.NotEqual(lockedZh, lockedEn);

        Assert.False(string.IsNullOrWhiteSpace(staleZh));
        Assert.False(string.IsNullOrWhiteSpace(staleEn));
        Assert.Contains("版本", staleZh);
        Assert.Contains("刷新项目库", staleZh);
        Assert.Contains("version", staleEn);
        Assert.Contains("Refresh the library", staleEn);
        Assert.DoesNotContain("关闭项目", staleZh);
        Assert.DoesNotContain("Close the project", staleEn, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("locked", staleEn, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Protect another writer's lease and identity.</summary>
    [Fact]
    public void ProbeDetectsHeldLeaseWithoutReleasingOrLeakingOwner()
    {
        var calls = new List<(LibraryRevision Revision, Guid Session, WriterOperation Operation)>();
        var foreign = Guid.NewGuid();
        var result = EditorSession.ProbeWriterLease(() => Head, (revision, session, operation) =>
        {
            calls.Add((revision, session, operation));
            Assert.NotEqual(foreign, session);
            return operation == WriterOperation.Acquire ? new BusyWriter("someone-else", 63) : null;
        });

        Assert.Equal(WriterLeasePresence.Held, result);
        var call = Assert.Single(calls);
        Assert.Equal(WriterOperation.Acquire, call.Operation);
        Assert.Equal(Head, call.Revision);
        Assert.NotEqual(Guid.Empty, call.Session);
    }

    /// <summary>Release only the lease acquired by this probe.</summary>
    [Fact]
    public void ProbeReleasesOnlyItsOwnTransientLeaseWithSameSession()
    {
        var calls = new List<(LibraryRevision Revision, Guid Session, WriterOperation Operation)>();
        var result = EditorSession.ProbeWriterLease(() => Head, (revision, session, operation) =>
        {
            calls.Add((revision, session, operation));
            return null;
        });

        Assert.Equal(WriterLeasePresence.Absent, result);
        Assert.Equal(2, calls.Count);
        Assert.Equal(WriterOperation.Acquire, calls[0].Operation);
        Assert.Equal(WriterOperation.Release, calls[1].Operation);
        Assert.Equal(calls[0].Revision, calls[1].Revision);
        Assert.Equal(calls[0].Session, calls[1].Session);
        Assert.NotEqual(Guid.Empty, calls[0].Session);

        EditorSession.ProbeWriterLease(() => Head, (revision, session, operation) =>
        {
            calls.Add((revision, session, operation));
            return null;
        });
        Assert.NotEqual(calls[0].Session, calls[3].Session);
    }

    /// <summary>Avoid releasing a lease after refused acquisition.</summary>
    [Theory]
    [InlineData(LibraryDeleteFeedback.StateCode)]
    [InlineData(LibraryDeleteFeedback.NotFoundCode)]
    public void ProbeAcquireRefusalsMeanAbsentWithoutRelease(int code)
    {
        int calls = 0;
        var result = EditorSession.ProbeWriterLease(() => Head, (_, _, operation) =>
        {
            calls++;
            Assert.Equal(WriterOperation.Acquire, operation);
            throw new LibraryOperationException(code, "Writer lease rejected");
        });
        Assert.Equal(WriterLeasePresence.Absent, result);
        Assert.Equal(1, calls);
    }

    /// <summary>Keep unavailable lease information distinct from a definite result.</summary>
    [Fact]
    public void ProbeTransportErrorsDoNotClaimLeaseIsFreeOrLocked()
    {
        int leaseCalls = 0;
        Assert.Equal(WriterLeasePresence.Unknown, EditorSession.ProbeWriterLease(() => Head, (_, _, _) =>
        {
            leaseCalls++;
            throw new LibraryOperationException(-100007, "Writer lease rejected (-100007)");
        }));
        Assert.Equal(1, leaseCalls);

        leaseCalls = 0;
        Assert.Equal(WriterLeasePresence.Unknown, EditorSession.ProbeWriterLease(
            () => throw new IOException("connection lost"), (_, _, _) =>
            {
                leaseCalls++;
                return null;
            }));
        Assert.Equal(0, leaseCalls);

        Assert.Equal(WriterLeasePresence.Absent, EditorSession.ProbeWriterLease(
            () => throw new LibraryOperationException(LibraryDeleteFeedback.NotFoundCode, "missing"),
            (_, _, _) => throw new InvalidOperationException("Must not lease a missing row")));
    }

    /// <summary>Finish the probe even when transient cleanup fails.</summary>
    [Fact]
    public void ProbeReleaseFailureStillReturnsAbsentAndEndsCleanly()
    {
        var operations = new List<WriterOperation>();
        var result = EditorSession.ProbeWriterLease(() => Head, (_, _, operation) =>
        {
            operations.Add(operation);
            if (operation == WriterOperation.Release) throw new IOException("connection dropped");
            return null;
        });

        Assert.Equal(WriterLeasePresence.Absent, result);
        Assert.Equal(new[] { WriterOperation.Acquire, WriterOperation.Release }, operations);
        Assert.Throws<ArgumentNullException>(() => EditorSession.ProbeWriterLease(null!, (_, _, _) => null));
        Assert.Throws<ArgumentNullException>(() => EditorSession.ProbeWriterLease(() => Head, null!));
    }
}
