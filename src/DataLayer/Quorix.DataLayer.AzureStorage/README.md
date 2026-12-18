# Quorix.DataLayer.AzureStorage

Production storage: Azure Table Storage for live state, Blob Storage for the transparency log, Parquet record and read views, and Queue Storage for the pipeline.

**Status:** Scaffold only.

## Why

- Azure Storage is the only datastore. There is no SQL database.
- Each query pattern has its own table and key design; a whole object lives in one partition so it can be written in one atomic batch.

## Key types

| Type or member | Purpose |
| --- | --- |
| Table repositories | Over the tables in the spec's key design (`Agents`, `Theses`, `EdgesOut`, `Due` and the rest). Planned. |
| Consistency | Uniqueness by insert-if-absent; updates carry an ETag. |

## Dependencies

`Quorix.Domain`, `Azure.Data.Tables`, `Azure.Storage.Blobs`, `Azure.Storage.Queues`.

## License

GPL-3.0. See [LICENSE](../../../LICENSE).
