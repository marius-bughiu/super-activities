namespace Super.Coordination.Activities;

/// <summary>
/// The operations on super.coordination in SQL Server. Each batch locks the row, or the gap where it belongs,
/// before it decides. Two jobs therefore never decide about one key at the same time.
/// </summary>
internal static class SqlRecords
{
    private static readonly Dictionary<RecordOperation, string> All = new()
    {
        [RecordOperation.Claim] = Batch($"""
            IF @done = 1 SET @answer = 3;
            ELSE IF @holder IS NOT NULL SET @answer = 2;
            ELSE
            BEGIN
                {Write(done: 0)}
            END;
            """),
        [RecordOperation.Renew] = Batch("""
            IF @holder = @me AND @done = 0
            BEGIN
                UPDATE super.coordination SET expires_at = @until WHERE resource_key = @name;
                SET @answer = 1;
            END;
            """),
        // An expired claim that nobody replaced still has its owner. No other job can have entered then.
        [RecordOperation.Complete] = Batch("""
            UPDATE super.coordination SET done = 1, expires_at = @until, outputs = @outputs
            WHERE resource_key = @name AND owner = @me;
            SET @answer = @@ROWCOUNT;
            """),
        [RecordOperation.Release] = Batch("""
            DELETE FROM super.coordination WHERE resource_key = @name AND owner = @me AND done = 0;
            SET @answer = @@ROWCOUNT;
            """),
        [RecordOperation.Find] = Batch("SET @answer = CASE WHEN @done = 1 THEN 3 WHEN @holder IS NOT NULL THEN 2 ELSE 0 END;"),
        [RecordOperation.Mark] = Batch($"""
            IF @done = 1 SET @answer = 3;
            ELSE IF @holder IS NOT NULL SET @answer = 2;
            ELSE
            BEGIN
                {Write(done: 1)}
            END;
            """),
        [RecordOperation.Clear] = Batch("""
            IF @done = 0 SET @answer = 2;
            ELSE IF @done = 1
            BEGIN
                DELETE FROM super.coordination WHERE resource_key = @name;
                SET @answer = 1;
            END;
            """)
    };

    internal static IEnumerable<KeyValuePair<RecordOperation, string>> Statements => All;

    internal static string Get(RecordOperation operation) => All[operation];

    // The hints keep the row or its gap locked until the end, also when no row is there yet. The time is read
    // after a wait for that lock. DATEADD needs numbers that fit an int.
    private static string Batch(string work) => $"""
        SET NOCOUNT ON;
        SET XACT_ABORT ON;
        DECLARE @name varchar(100) = @key, @me varchar(32) = {(work.Contains("@me") ? "@owner" : "NULL")},
            @holder varchar(32), @done bit, @kept nvarchar(max), @expiry datetime2(3), @answer int = 0;
        BEGIN TRANSACTION;
        SELECT @holder = owner, @done = done, @kept = outputs, @expiry = expires_at
        FROM super.coordination WITH (UPDLOCK, HOLDLOCK) WHERE resource_key = @name;
        DECLARE @now datetime2(3) = SYSUTCDATETIME();
        {(work.Contains("@until") ? "DECLARE @until datetime2(3) = DATEADD(millisecond, CAST(@time % 1000 AS int), DATEADD(second, CAST(@time / 1000 AS int), @now));" : "")}
        IF @expiry <= @now SELECT @holder = NULL, @done = NULL;
        {work}
        COMMIT TRANSACTION;
        SELECT CONCAT(@answer, CASE WHEN @answer = 3 THEN @kept END);
        """;

    private static string Write(int done) => $"""
        UPDATE super.coordination SET owner = @me, done = {done}, expires_at = @until, outputs = {(done == 1 ? "@outputs" : "NULL")}
        WHERE resource_key = @name;
        IF @@ROWCOUNT = 0
            INSERT INTO super.coordination (resource_key, owner, done, expires_at, outputs)
            VALUES (@name, @me, {done}, @until, {(done == 1 ? "@outputs" : "NULL")});
        SET @answer = 1;
        """;
}
