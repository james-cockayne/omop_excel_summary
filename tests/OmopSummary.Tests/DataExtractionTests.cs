using Dapper;
using DuckDB.NET.Data;
using OmopSummary.Extraction;

namespace OmopSummary.Tests;

[TestClass]
public class DataExtractionTests
{
    [TestMethod]
    [DataRow("cdm", true)]
    [DataRow("custom_cdm", true)]
    [DataRow("cdm", false)]
    public void ExtractAll_ReadsDuckDbDatabase(string schema, bool populated)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.duckdb");
        var domains = new[]
        {
            ("condition_occurrence", "condition_concept_id"),
            ("measurement", "measurement_concept_id"),
            ("observation", "observation_concept_id"),
            ("device_exposure", "device_concept_id"),
            ("procedure_occurrence", "procedure_concept_id"),
            ("drug_exposure", "drug_concept_id"),
            ("visit_occurrence", "visit_concept_id"),
            ("death", "cause_concept_id"),
        };

        try
        {
            using (var connection = new DuckDBConnection($"Data Source={dbPath}"))
            {
                connection.Open();
                connection.Execute($"""
                    CREATE SCHEMA {schema};
                    CREATE TABLE {schema}.concept (
                        concept_id INTEGER, concept_name VARCHAR,
                        concept_code VARCHAR, vocabulary_id VARCHAR);
                    CREATE TABLE {schema}.person (
                        year_of_birth INTEGER, gender_concept_id INTEGER, race_concept_id INTEGER);
                    """);

                if (populated)
                {
                    connection.Execute($"""
                        INSERT INTO {schema}.concept VALUES (1, 'Test concept', 'TEST', 'Test vocabulary');
                        INSERT INTO {schema}.person VALUES
                            (YEAR(CURRENT_DATE) - 42, 1, 1),
                            (YEAR(CURRENT_DATE) - 43, 1, 1),
                            (NULL, 0, NULL);
                        """);
                }

                foreach (var (table, column) in domains)
                {
                    connection.Execute($"CREATE TABLE {schema}.{table} ({column} INTEGER)");
                    if (populated)
                    {
                        connection.Execute($"""
                            INSERT INTO {schema}.{table} SELECT 1 FROM range(12);
                            INSERT INTO {schema}.{table} VALUES (0), (NULL);
                            """);
                    }
                }

                connection.Execute($"""
                    ALTER TABLE {schema}.visit_occurrence ADD COLUMN visit_type_concept_id INTEGER;
                    UPDATE {schema}.visit_occurrence SET visit_type_concept_id = visit_concept_id;
                    """);
            }

            var report = new DataExtractor(dbPath, schema).ExtractAll();

            Assert.AreEqual(Path.GetFileName(dbPath), report.BasicStats.DatabaseName);
            Assert.AreEqual(populated ? 3L : 0L, report.BasicStats.PersonCount);
            CollectionAssert.AreEqual(
                Enumerable.Repeat(populated ? 14L : 0L, 8).ToArray(),
                new[]
                {
                    report.BasicStats.ConditionOccurrenceCount, report.BasicStats.MeasurementCount,
                    report.BasicStats.ObservationCount, report.BasicStats.DeviceExposureCount,
                    report.BasicStats.ProcedureOccurrenceCount, report.BasicStats.DrugExposureCount,
                    report.BasicStats.VisitOccurrenceCount, report.BasicStats.DeathCount,
                });
            Assert.AreEqual(populated ? 3L : 0L, report.Demographics.TotalCount);
            Assert.HasCount(populated ? 1 : 0, report.Demographics.AgeGroups);
            if (populated)
            {
                Assert.AreEqual("40-44", report.Demographics.AgeGroups[0].Label);
                Assert.AreEqual(2L, report.Demographics.AgeGroups[0].Count);
                Assert.AreEqual("Test concept", report.Demographics.GenderBreakdown[0].ConceptName);
                Assert.AreEqual(2L, report.Demographics.GenderBreakdown[0].Count);
                Assert.AreEqual("Unknown", report.Demographics.RaceBreakdown[1].ConceptName);
            }

            var conceptStats = new[]
            {
                report.Conditions, report.Measurements, report.Observations,
                report.DeviceExposures, report.ProcedureOccurrences, report.DrugExposures,
            };
            foreach (var stats in conceptStats)
            {
                Assert.AreEqual(populated ? 14L : 0L, stats.TotalCount);
                Assert.HasCount(populated ? 1 : 0, stats.TopConcepts);
                if (populated)
                {
                    var concept = stats.TopConcepts[0];
                    Assert.AreEqual(10L, concept.Count);
                    Assert.AreEqual(1, concept.ConceptId);
                    Assert.AreEqual("Test concept", concept.ConceptName);
                    Assert.AreEqual("TEST", concept.ConceptCode);
                    Assert.AreEqual("Test vocabulary", concept.Vocabulary);
                }
            }

            Assert.AreEqual(populated ? 14L : 0L, report.Visits.TotalCount);
            Assert.AreEqual(populated ? 14L : 0L, report.Deaths.TotalCount);
            Assert.HasCount(populated ? 1 : 0, report.Visits.VisitTypeBreakdown);
            Assert.HasCount(populated ? 1 : 0, report.Deaths.CauseBreakdown);
            if (populated)
            {
                Assert.AreEqual(12L, report.Visits.VisitTypeBreakdown[0].Count);
                Assert.AreEqual(12L, report.Deaths.CauseBreakdown[0].Count);
            }

            Assert.HasCount(7, report.DataQuality.DomainCoverages);
            foreach (var coverage in report.DataQuality.DomainCoverages)
            {
                Assert.AreEqual(populated ? 14L : 0L, coverage.TotalRecords);
                Assert.AreEqual(populated ? 12L : 0L, coverage.RecordsWithValidConcept);
                Assert.AreEqual(populated ? 12 * 100.0 / 14 : 0, coverage.CoveragePercent, 0.0001);
            }
        }
        finally
        {
            File.Delete(dbPath);
        }
    }
}
