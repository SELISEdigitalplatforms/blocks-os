# SeliseBlocks.Driver.OS

## Overview

One package for the Blocks drivers. They run in the caller's process, so no Blocks service has to be called.
Version 5.0.0 holds the Storage driver, whose surface is exactly that of `SeliseBlocks.StorageDriver.OS` 4.2.0 (same types,
members and namespaces: `StorageDriver`, `DomainService.Storage`, `Storage.DomainService.*`), the Localization driver
(`SeliseBlocks.Localization.OS` 4.0.2) and the Monitor driver (`SeliseBlocks.MonitorDriver.OS` 5.0.0), see below. Each part
keeps its old assembly (`Storage.Driver.dll`, `Eurolm.Driver.dll`, `Observability.Driver.dll`); `Blocks.Driver.dll` holds
only `RegisterBlocksDriverServices`.

To move from `SeliseBlocks.StorageDriver.OS`, replace the package reference with `SeliseBlocks.Driver.OS`; no source change
is needed. Do not reference both packages in one project (the same types would exist twice). The package depends on
`SeliseBlocks.Secrets.OS`, which stays its own package.

## Installation

```
dotnet add package SeliseBlocks.Driver.OS
```

## Usage

Register the dependencies in your application's `Program.cs`:

```csharp
builder.Services.RegisterBlocksDriverServices();   // every part
// or one part: builder.Services.RegisterBlocksStorageServices();
```

A host may register its own `Storage.DomainService.Services.IStorageLockProvider` before this call; the default holds the
lock inside the process.

### Localization

The Localization part is `SeliseBlocks.Localization.OS` 4.0.2 in this package: the same assembly (`Eurolm.Driver`),
`IEurolmDriverService` and `RegisterBlocksEurolmServices()`. The domain types moved from `Eurolm.DomainService.*` to
`Localization.DomainService.*` (the same classes); update those `using` lines when you switch packages.

### Monitor

The Monitor part is `SeliseBlocks.MonitorDriver.OS` 5.0.0 in this package: the same assembly (`Observability.Driver`),
`IObservabilityDriverService` and `RegisterBlocksObservabilityServices()`. The request and response types moved from
`DomainService.*` to `Monitor.DomainService.*` (the same classes); update those `using` lines when you switch packages.
The part starts no background work. Heartbeats from `HandlePingAsync` are kept in memory unless the host registers its
own `Monitor.DomainService.Health.IHeartbeatStore` first.

## Features

### Generates pre-signed URLs for secure file uploads

**Request:**

```json
{
  "itemId": "string",
  "metaData": "string",
  "name": "string",
  "parentDirectoryId": "string",
  "tags": "string",
  "accessModifier": "string"
}
```

**Response:**

```json
{
  "uploadUrl": "string",
  "fileId": "string"
}
```

### Supports secure file downloads

**Request:**

```json
{
  "url": "string",
  "accessModifier": 0,
  "itemId": "string",
  "tags": ["string"],
  "metaData": {
    "additionalProp1": {
      "type": "string",
      "value": "string"
    }
  },
  "name": "string",
  "parentDirectoryID": "string",
  "systemName": "string",
  "type": 0,
  "typeString": "string",
  "createDate": "2025-02-19T09:29:35.513Z",
  "createdBy": "string",
  "language": "string",
  "tenantId": "string",
  "sizeInBytes": 0
}
```

**Response:**

```json
{
  "DownloadUrl": "string"
}
```

### Efficient file deletion and management

**Request:**

```json
{
  "FileId": "string"
}
```

**Response:**

```json
{
  "Success": true,
  "Message": "File deleted successfully"
}
```
