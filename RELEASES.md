# Release History

## 2.9.0 (unreleased)

Minor: the public API adds members and removes none. The node record format changes, and records
written by earlier versions still read. Parse results change for documents with a DTD.

- **Node records keep the ID flags.** `NodeSerializer` writes `XdmAttribute.IsId`,
  `XdmAttribute.IsIdRef` and `XdmElement.IsIdContent`, and `NodeReader` reads them back. Before,
  they read back as `false`, so `fn:id`, `fn:idref` and `fn:element-with-id` found nothing in a
  store that reads nodes from their records, such as a database.
  - The flags use bits of the flags byte that earlier versions never set: attribute bits 2 and 3,
    element bit 3. A record has the same length as before, and there is no version byte. Call this
    node record format revision 2.
  - A record written by 2.8.1 or earlier reads with the flags `false`. To get the flags for such a
    document, store it again from its text. A record written by 2.9.0 and read by an earlier
    version also gives the flags `false`.
- **`NodeFlags` has three new members**: `AttributeIsId` (bit 2), `AttributeIsIdRef` (bit 3) and
  `ElementIsIdContent` (bit 3). They have the values of `HasChildren` and `InlineChildren`: a bit
  means different things in different node kinds. `InlineChildren` was never written; its
  documentation now says so. It is not obsolete. `ToString()` of a `NodeFlags` value may print an
  alias name, for example `AttributeIsId` for `HasChildren`.
- **A DTD attribute-list declaration gives an attribute its type when the DTD does not declare the
  element.** Before, `XmlDocumentParser` set `IsId` and `IsIdRef` from a DTD only when the DTD also
  had an `<!ELEMENT>` declaration for the element. XML 1.0 gives the declared type without one. In
  a document whose DTD has only `<!ATTLIST>` declarations, `ID`, `IDREF` and `IDREFS` attributes
  are now marked, so `fn:id` and `fn:idref` find them.
- **The parser reads DTD attribute types through internal members of System.Xml**, as it did
  before for declared elements. On a .NET version without them, the parser marks no attribute from
  the attribute-list lookup and writes one warning through `System.Diagnostics.Trace`. The warning
  starts with `PHOENIXMLDB_DTD_ID_REFLECTION`. A test on each target framework checks the members.
- **`XmlDocumentParser.DtdAttributeTypesAvailable`** (new, static, read-only) is `true` when the
  parser found those members. Check it at startup and warn through your own logger: `Trace` output
  is not seen unless a listener is added.
- **`DynamicDependency` attributes name those members**, so that trimming keeps them in an app
  that uses the parser. The trim analysis warnings on that reflection are suppressed, so an app
  that publishes trimmed with warnings as errors builds. Before, it failed on IL2026, IL2070 and
  IL2075 from Core.

## 2.8.1 — 2026-12-09

Patch: the public API does not change.

- **`XmlSerializer` writes a carriage return in text as `&#xD;`.** Before, a carriage return in
  text was written as a line feed, so the text changed when the output was parsed again. A
  carriage return followed by a line feed is written as `&#xD;` and a line feed. Attribute
  values are written as before. Fixes #65.
- **Bounding the pattern facets of a schema builds a new list.** When Core bounds the regular
  expressions of a schema's pattern facets, it now builds a new list of patterns and puts it in
  place in one step. A validation that already reads the old list keeps it unchanged.

## 2.8.0 — 2026-12-03

Minor: the public API adds members and removes none, so code that built against 2.7 still builds.
Some defaults and results change. Read the first three items before you upgrade: XInclude reads
no local file until you name the folders it may read, and an XInclude that is turned off is an
error. The package now also targets net11.0, next to net8.0 and net10.0.

- **XInclude reads local files only from folders you approve.**
  `LocalFileResourceResolver.AllowedRoots` (new) lists the folders that local files may be read
  from, with everything below them. It is empty by default, and then no local file is read: the
  default resolver of `XIncludeOptions` includes no local file. To include local files, set
  `XIncludeOptions.Resolver` to a `LocalFileResourceResolver` with `AllowedRoots`. A file is read
  only when its path, with every link resolved, is under a root. On Windows, a root reached
  through a link whose target contains `..` is not used. This can be checked on Linux (not
  Android) and Windows; on other systems every local file is refused. `AllowRemote` allows only
  `http:` and `https:` resources, never a file, and a `file:` URI that names another computer is
  always refused.
- **`XIncludeProcessor.Expand` throws `InvalidOperationException` when `XIncludeOptions.Enabled`
  is `false`.** Before, `Expand` did not look at `Enabled` and expanded the document. Now it
  throws before it changes or reads the document. Check `Enabled` before you call it.
- **An XInclude error does not always name the resource.** When a local file cannot be read, or
  its text cannot be decoded, and when a same-document reference selects no nodes, the message
  does not contain the URI, which can include the host's base path. The error kind and the fatal
  flag are as before.
- **XInclude limits for a whole expansion.** `XIncludeOptions.MaxResourceRequests` (new, 1,024
  by default) limits how many resources one `Expand` call asks its resolver for, at every level
  and in `xi:fallback`, whether or not it gets them. `XIncludeOptions.MaxTotalResourceBytes` (new,
  128 MiB by default) limits how many bytes `LocalFileResourceResolver` reads in all for one call.
  `LocalFileResourceResolver.MaxResourceBytes` is 64 MiB by default; with the option of the same
  name on `XIncludeOptions`, the lower of the two applies. Passing a limit is fatal
  (`XIncludeErrorKind.LimitExceeded`). A value of 0 or less means no limit.
- **`accept` and `accept-language` on `xi:include` may contain only the characters U+0020 to
  U+007E** (XInclude 1.1, section 3.1). Any other character is a fatal `MalformedInclude` error,
  found before any resource is read; `xi:fallback` does not apply. The message names the
  attribute, not its value.
- **XPointer `xmlns()` parts follow the grammar** `NCName S? '=' S? EscapedNamespaceName`. A part
  that does not match binds nothing and is ignored, as are parts for the `xml` and `xmlns`
  prefixes or namespaces. The namespace name is not trimmed, and an empty one binds the prefix to
  no namespace. `element()` data is checked before it is used.
- **Schema cache limits.** `SchemaCacheOptions` has three new options: `MaxConcurrentCompilations`
  (4 by default), `MaxWaitingRequests` (256) and `MaxWaitTime` (30 seconds). A request that would
  pass one of them fails with the new `SchemaCacheBusyException`. That exception says nothing
  about the schema, and the same request may succeed later. The constructor checks the ranges
  that the options document.
- **A cached schema is given to a request only when that request may have it.** The request must
  supply the same `SchemaSource` documents that were supplied when the schema was compiled, and
  its own gate must admit every other document, by opening it or through its versions. Within
  `CheckInterval` an admission can be used again. Otherwise the request compiles for itself, and
  that result is not cached. Requests that arrive together share one compilation. A failure or a
  cancellation is not shared: each waiting request then compiles for itself. A schema in the cache
  is replaced only when a new compilation succeeds.
- **Schema addresses are checked and written in one form.** A schema or catalog address that
  cannot be made again from its own absolute URI is refused with `SchemaCompilationException`.
  Documents whose addresses are equal as a `Uri` but whose content differs make the compilation
  fail. `CompiledSchema.Roots` and `SchemaDocumentVersion.Uri` hold the normalized URI, so its
  `OriginalString` can differ from the spelling you gave. An address that a catalog chooses is used
  or fails; nothing else is tried.
- **Schema limits count what is asked for.** `MaxDocuments` counts each address once, before it
  is read, whether or not it can be read. `MaxTotalBytes` counts every byte that a stream returns,
  also from a document that is then refused. Not-well-formed schema documents are reported when
  they are read, with the same rule for roots and other documents.
- **XML catalogs read each file once per load**, whether it is reached through `nextCatalog`,
  delegation or both, and a catalog that names itself or delegates to itself ends.
  `XmlCatalog.MaxCatalogFiles` counts the files reached through delegation too. The string form of
  `XmlCatalog.Identity` changed, so do not compare it with one stored by an earlier version.
- **A node names the store that holds it.** `XdmNode.Store` (new) and `IXdmNodeStore` (new) say
  which store assigned a node's ids. `AttachStore` sets it once; attaching a node to a second
  store throws. `NamespaceId.XQueryLocal` (14) is reserved for the XQuery local-functions
  namespace.
- **Document order after an update.** A store can implement `IXdmDocumentOrder` (new) to give the
  order of a tree that an update changed. `XdmNode.CompareDocumentOrder` asks it for two nodes of
  that store with the same tree ordinal; otherwise the ids decide, as before. The order is total
  only when stores follow the rules of `IXdmDocumentOrder`. In particular, a node of another store,
  or a node with no store, must not have a tree ordinal of such a store when it can be compared
  with that store's nodes.
- **Deep documents.** `XmlDocumentParser` and `XmlSerializer` keep their open elements in a stack
  of their own, so the depth of a document no longer depends on the thread's stack. Node ids,
  order and output are unchanged.
- **net11.0.** The package targets net8.0, net10.0 and net11.0, and builds with SDK 11.

## 2.7.0 — 2026-11-20

Minor because the public API adds members and marks two obsolete. Nothing is removed, and code that
uses an obsolete member still compiles; a project that treats warnings as errors sees CS0618 until
it moves to the replacement. One source change: the parameter of `AddNameIndex(string?)` is named
`namespaceName`, so a call that names the argument `namespaceUri:` does not compile.

- **A name index keeps its namespace name exactly as given.** `NameIndexDefinition` has a new
  property, `NamespaceName` (`string?`). A namespace name is compared as a string, codepoint by
  codepoint, so `http://example.com` and `http://example.com/` are different namespaces. An index
  declared with `AddNameIndex("http://example.com")` matches the elements in that namespace. Any
  non-empty string is accepted, relative names included, as the XML parser accepts them. `null` or
  an empty string indexes names in all namespaces.
- **`NameIndexDefinition.NamespaceUri` is obsolete.** A `System.Uri` normalizes its text
  (`http://example.com` becomes `http://example.com/`). The property reads and writes
  `NamespaceName` through `Uri.OriginalString`; its getter is `null` for a name that is not a URI
  reference.
- **`IndexConfiguration.AddNameIndex(Uri)` is obsolete.** Use `AddNameIndex(string)`. The `Uri`
  overload stores `Uri.OriginalString`, and its parameter has no default value. `AddNameIndex()` with
  no argument selects the string overload and indexes names in all namespaces. An untyped `null`
  argument is ambiguous between the two overloads; pass `(string?)null`.
- **The parameter of `AddNameIndex(string?)` is named `namespaceName`.** The code analysis rule CA2234
  does not tell callers to use the `Uri` overload.
- **`XsDateTime.IsDateTimeStamp`** is a new `init` property (default `false`). It marks a value of the
  derived type `xs:dateTimeStamp`, so that a type check can tell it from an `xs:dateTime` value with a
  timezone. It takes no part in equality, hashing or ordering, and a `with` copy keeps it.

The obsolete members are removed in the next major version.

## 2.6.2 — 2026-11-18

Patch: XML parsing with `preserveWhitespace: false`. No API changes. The XQuery and Xslt engines
parse with `preserveWhitespace: true` and are not affected.

- **With `preserveWhitespace: false`, the parser removes a whitespace-only text node only in
  element-only content** (indentation between elements). It keeps the node:
  - in mixed content, that is, an element that also has a text child that is not whitespace:
    `<p>a <b>b</b> <i>c</i></p>` reads back as `a b c`;
  - under `xml:space="preserve"`, until an inner `xml:space="default"` (XML 1.0 §2.10);
  - when the node is a CDATA section.

  Whitespace from character and entity references counts as whitespace. `preserveWhitespace: true`
  keeps all whitespace. Stored documents are not rewritten. A document parsed with
  `preserveWhitespace: false` can have more nodes than with 2.6.1: the mixed-content spaces.

- **Cost.** With `preserveWhitespace: false` the parser reads the input two times, because node
  ids follow document order and are contiguous, and the decision for a whitespace node is known
  only at the end tag of its parent. A seekable stream is read again from its start position; a
  `TextReader` or a forward-only stream is buffered once. On a 15.5 MB document, `Parse(Stream)`
  takes longer than in 2.6.1. `preserveWhitespace: true` reads the input one time.

## 2.6.1 — 2026-11-18

Patch: one message text. No API or behaviour changes. Released with PhoenixmlDb.XQuery and
PhoenixmlDb.Xslt 3.2.0, whose release gates ran on this source.

- **The message for a schema that requires XSD 1.1 says which part of the processor is XSD 1.0.**
  The engines use the XSD 1.1 built-in types and report `system-property('xsl:xsd-version')` as
  `1.1`; the schema layer compiles schema documents as XSD 1.0. The message reads: "This
  processor uses the XSD 1.1 built-in types, but compiles schema documents as XSD 1.0: it reads
  only the parts that vc:minVersion and vc:maxVersion leave to an XSD 1.0 processor." Only the
  wording changes: the same schemas load and fail.

## 2.6.0 — 2026-10-20

Minor because a schema-validated node's type annotation changes: a node of a union type is annotated
with the union, not with the member its value matched. A host that reads `TypeAnnotation` of such a
node sees the union's name. No API is removed or changed; serialized output does not change. The
database engine's gate on this release candidate (df34ec2) was identical to its 2.5.0 baseline.

- **Documentation: `IDocument` is a handle, not a snapshot.** Its documentation said the document is
  an immutable snapshot taken when it was retrieved; a read returns one committed version, whole,
  and which version is the implementation's to define (the engine: the version current when the
  read starts, or that of the enclosing read transaction). No code changes.

- **An element in several substitution groups (XSD 1.1) loads.** The XSD 1.1 compatibility layer
  keeps the first head in `substitutionGroup`, which the XSD 1.0 processor reads, and lists every
  head as expanded names in `urn:phoenixmldb:xsd11-compatibility:substitutionGroups`, an attribute
  the declaration keeps (`XmlSchemaElement.UnhandledAttributes`). The schema did not compile.
  Validation sees the first head only. QT3 substitution-020..025, with the XQuery change.

- **Behaviour change: a node validated against a union type is annotated with the union, not with
  the member type its value matched** (XDM 3.1 §3.3.1.2: the annotation is the governing type).
  `XmlDocumentParser` passes the union to `SchemaTypeAnnotator`; the annotator computes the typed
  value, which still comes from the first member the value is valid for. With the member as the
  annotation, `element(*, M)` matched an element declared with the union type U, and
  `element(*, U)` relied on union membership to match it. An xs:ID member still makes the content
  an ID. W3C XSLT match-195, match-211, with the XQuery and XSLT changes.

## 2.5.0 — 2026-10-13

Minor because it adds API. Nothing changes for existing callers that do not set an implicit
timezone. Serialized output does not change; a schema validation result can change for a value that
contains characters outside the Basic Multilingual Plane, because those are now counted as one
character each (the messages keep their wording).

### API

- **`ImplicitTimezone`**: the timezone a date, time or dateTime with none of its own is compared
  in. `XsDateTime`, `XsDate` and `XsTime` read `ImplicitTimezone.Current` where they read the
  machine's offset. It is the machine's timezone unless a host sets one with
  `ImplicitTimezone.Use(offset)`, for the code that runs until the result is disposed, so
  nothing changes for a host that does not use it.

### Schemas

- **A pattern facet counts characters as XML Schema does, by code point.** System.Xml hands a
  pattern to a .NET expression, which counts UTF-16 units, so a character outside the Basic
  Multilingual Plane (an emoji, a mathematical letter) was two characters to `.`, to a negated
  class (`[^a]`) and to a negated category (`\P{L}`, `\S`, `\D`, `\W`), and was not matched by
  the category it belongs to (`\p{L}`, `\d`, `\w`) or by a class or range that names it.
  `SchemaPatternGuard.MatchWholeCharacters`, which the compiler calls, now rewrites each of
  these. A value with no such character is matched by the pattern as written.
- **The length facets of a string type count characters, by code point.** `length`, `minLength`
  and `maxLength` on a type derived from `xs:string` or `xs:anyURI` counted UTF-16 units, so
  `maxLength="1"` refused one character outside the Basic Multilingual Plane and `minLength="2"`
  accepted it. That count is inside System.Xml, so after a schema compiles as written each such
  facet is replaced by a pattern for the same number of characters and the schema is compiled
  once more (`SchemaPatternGuard.CompileWithCharacterLengths`). The facets of a list type (a
  number of items) and of a binary type (a number of octets) are not touched. A diagnostic
  keeps the message and the rule of the facet (`cvc-maxLength-valid`), not those of the pattern.
  A schema with such facets takes longer to compile; a compiled schema is cached.

## 2.4.0 — 2026-10-09

**Breaking**, for code that builds `NodeReader` or reads string values of stored nodes directly.
PhoenixmlDb.XQuery and PhoenixmlDb.Xslt are unaffected.

- **BREAKING: `new NodeReader(buffer)` is removed.** A reader takes a `StringValueResolver`, or
  the caller uses `NodeReader.WithoutStringValueResolver(buffer)` to state that it has none.
- **BREAKING: `XdmNode.StrictStringValue` is on by default.** Reading the string value of a node
  that has children, no computed value and no resolver throws `InvalidOperationException`
  instead of returning `""`, which made string comparisons in cross-document queries silently
  wrong (#4). The AppContext switch `PhoenixmlDb.Xdm.StrictStringValue` = `false` restores the old
  behaviour.
- A node with no children and no resolver has the empty string value.
- **A schema that requires XSD 1.1 says so.** A schema whose `xs:schema` has
  `vc:minVersion="1.1"`, or that uses `xs:assert`, `xs:assertion`, `xs:alternative`,
  `xs:openContent`, `xs:defaultOpenContent` or `xs:override` outside a `vc:` guard, fails with a
  message that names the document and the constructs (for example "xs:assert (71)"), instead of
  "Root element is missing" or System.Xml's generic error. The processor implements XSD 1.0; no
  schema that loaded before stops loading.

## 2.3.0 — 2026-10-08

Minor because it adds API. Nothing changes for existing callers.

- **New: the shared schema layer, `PhoenixmlDb.Core.Schema`.** One place to load, compile, cache
  and validate against XSD schemas, so that every consumer resolves, caches, restricts and reports
  the same way. This release adds the layer. PhoenixmlDb.XQuery reads all its schema documents
  through it from its next release.

  - **`SchemaSource`**: a schema document the host supplies. `FromText(text, uri)`,
    `FromResource(assembly, name, uri)`, `FromStore(uri, open, version)`. Always named by an
    absolute URI; text with a relative URI is an `ArgumentException` rather than a resolve against
    the current directory. Each carries a version token (a content hash, or the store's version
    id).
  - **`ISchemaAccessGate`**: the one route by which any other schema document is read: a root
    named by URI and every `xs:include`, `xs:import` and `xs:redefine`. `OpenAsync` and
    `GetVersionAsync` both receive the absolute URI, the location as it was written, and the
    referring document. Nothing in the layer opens a file or a connection itself.
    `SchemaAccessGate.SuppliedOnly` admits nothing; `SchemaAccessGate.LocalFiles(roots…)` admits
    files under the given directories, decided on the path of the opened file on Linux and
    Windows; on other platforms it refuses any path with a symbolic link below a root. **The roots
    must be writable only by the operator.** There is no gate that fetches from the network; a
    host that wants one supplies it.
  - **`SchemaCompiler.CompileAsync`** (and a blocking `Compile`) reads the whole closure first,
    each document once, then compiles from memory and fetches nothing while compiling. It returns
    a `CompiledSchema`: the compiled `XmlSchemaSet`, and every document of the closure with the
    version compiled.
  - **`SchemaCache`**: keeps compiled schemas until **any** document of their closure changes,
    not only a root. `CheckInterval` (30 s by default; zero asks on every use; infinite never
    asks), `Invalidate(uri)`, `Clear()`, at most 256 schemas, least recently used out first.
    Requests that arrive together compile once; a failed compilation is not kept.
    `SchemaCache.Default` is shared; a host can make its own.
  - **`SchemaValidator.Validate`**: one call, one result: `IsValid`, the diagnostics in document
    order, and `Truncated` when validation stopped early.
  - **`SchemaDiagnostic`**: severity, message, source URI, line, column, for compilation and
    validation alike. `SchemaCompilationException` carries them. A validation error also has
    `Code`, the XSD validation rule it reports (`cvc-complex-type.2.4.a`, `cvc-pattern-valid`),
    and `MessageId`, the schema processor's own name for the message, which is the same for every
    diagnostic of one kind whatever its text says. Both come from which message System.Xml raised,
    never from the wording of a message. A message that covers two rules (a duplicate key and a
    duplicate unique value; an abstract element and an abstract type) has an id and no code. Both
    are `null` on a runtime where System.Xml's private state cannot be read, and the ids are
    System.Xml's names, not a contract of this library.
  - **`XmlCatalog`**: OASIS XML Catalogs 1.1, every entry of it (`uri`, `system`, `public`,
    `rewriteURI`, `rewriteSystem`, `uriSuffix`, `systemSuffix`, `delegateURI`, `delegateSystem`,
    `delegatePublic`, `group`, `nextCatalog`, with `xml:base` and `prefer`), set through
    `SchemaCompileOptions.Catalog`. Names compare after the specification's URI normalization,
    and a `urn:publicid:` name is read as the public identifier it stands for. A catalog only
    renames: what it maps a name to is still read from a source or through the gate. A catalog
    that an entry delegates to is read when the catalog is loaded, not at the first lookup.

  **Defaults that are stricter than a bare `XmlSchemaSet` or validating reader:**

  - A referenced schema document that cannot be read **fails the compilation**. System.Xml
    reports it as a warning and compiles what is left, so an `xs:import` nothing else used
    compiled silently without it.
  - A schema document may not have a document type declaration, and may not nest deeper than 512
    levels.
  - Validation: the document element **must be declared by the schema** (`RequireDeclaredRoot`).
    System.Xml says nothing about an element it has no declaration for, so a document validated
    against a schema for another vocabulary was reported valid. `xsi:schemaLocation` and inline
    schemas in the instance are never followed, and the instance may not have a document type
    declaration.
  - A cached schema is given to a request only after that request's own gate has admitted every
    document of it. A gate object that the cache has not seen is always asked first; after that
    its answer holds for one `CheckInterval`. A host that uses one gate object for many requests
    and needs a withdrawn permission to take effect at once sets `CheckInterval` to
    `TimeSpan.Zero`.

  **Limits** (`SchemaCompileOptions`, all settable): 16 MiB for one schema document, 64 MiB for
  one compilation, 1,024 documents. No more than the limit is taken from any stream. Validation:
  1,000 diagnostics; no depth limit unless the host sets `MaxDepth`. A catalog: 64 files.

  **Pattern facets.** `SchemaCompileOptions.PatternMatchTimeout` bounds one match of an
  `xs:pattern` facet, in compilation and in every validation against the compiled schema. It is
  off by default (`null`). With it, a schema whose own enumeration, default or fixed values run
  past the limit does not compile, and a validation that runs past it stops with
  `PatternTimedOut` (and `Truncated`) set. A host that compiles schemas or validates documents it
  does not trust should set it. It reaches System.Xml's compiled expressions through private
  state; on a runtime where that is not possible, a schema that declares a pattern does not
  compile with a limit set, instead of being left unbounded.

  **XSD 1.1.** The processor is System.Xml's, which implements XSD 1.0. With
  `Xsd11Compatibility` (on by default) the parts a schema marks as 1.1-only with `vc:` attributes
  are left out, as XSD 1.1 §4.2.2 says a 1.0 processor is to, and `xs:dayTimeDuration`,
  `xs:yearMonthDuration` and `xs:dateTimeStamp` are read as the 1.0 types they restrict. The 1.1
  type's own constraint is not applied: an `xs:dayTimeDuration` of `P1Y` is accepted.

  **Known gaps:**

  - A `CompiledSchema` is not opaque: its `XmlSchemaSet` exposes every declaration, and
    `Documents` lists each document's URI. A host that must keep those from the code it runs
    keeps the object to itself.

## 2.2.0 — 2026-10-06

Minor because it adds API. Nothing changes for existing callers.

- **New: `XmlDocumentParser.SchemaTypeAnnotator`.** A schema-validating parse annotates each
  element and attribute with its schema type's qualified name. That cannot work for a node whose
  type is anonymous, which has no name: the node stayed `xs:untyped` (or `xs:untypedAtomic`) and
  could not be told from one that was never validated. `SchemaTypeAnnotator` is an optional
  callback: given the schema type the reader reports (for a union, the member that matched), it
  returns the annotation to record, or `null` to keep the default. Left unset, the parser behaves
  exactly as before. The party that owns the schemas can use it to give anonymous types names of
  its own and resolve them again later; PhoenixmlDb.XQuery does so from its next release, which
  therefore needs this version.

## 2.1.0 — 2026-10-05

- **Indented serialization writes LF on every OS.** `XmlSerializer` used `Environment.NewLine`, so
  indented output was CRLF on Windows and LF elsewhere, and the same document serialized to
  different bytes per OS. It now writes LF everywhere, matching the engines (phoenixmldb-xslt #249,
  phoenixmldb-xquery #142). The CI now also runs the test suites on Windows, and that job gates
  publishing.
- **`XdmValue.From(DateTime)` works.** It threw `NotSupportedException` while `DateTimeOffset` was
  accepted. A `DateTime` with `Kind` `Utc` is stored as an `xs:dateTime` at offset Z, and one with
  `Kind` `Local` at the machine's offset for that moment. `Kind` `Unspecified` throws
  `ArgumentException`: it names no instant, and a stored `xs:dateTime` always carries an offset, so
  guessing one would store a plausible wrong value. `XdmValue.To<DateTime>` returns the stored
  instant as a UTC `DateTime`.
- **`From`'s error names the value's runtime type,** not the call site's type argument (which was
  `Object` for every value passed through `object`).
- **Documentation:** `ContainerOptions.DefaultMetadataNamespace`, when unset, resolves unqualified
  metadata names to `https://schemas.phoenixml.dev/2026/app`, the engine's namespace for
  application data. The 2.0.0 notes below said `.../2026/meta`, which is reserved for metadata the
  engine itself sets and is never the default.
- **Documentation:** `IStorageEngine.BackupTo`'s `destinationPath` is the full path of the backup
  file to create or replace, not a directory; its parent directories are created. The backup is a
  consistent point-in-time snapshot, and `compact` omits free pages. The 2.0.0 docs said
  "directory", which the engine and every caller contradict: an implementation that followed them
  failed with an IOException, and only after the full copy.

## 2.0.0 — 2026-09-15

**Major because it breaks builds, not only behaviour.** Part of the coordinated
namespace-consolidation train: `PhoenixmlDb.Core`, `PhoenixmlDb.XQuery` and `PhoenixmlDb.Xslt`
all move to 2.0.0 together.

> **This follows 1.7.0 directly.** Core was not part of the 1.8.0 train — it was unchanged, so
> nothing was published for it — and there is no Core 1.8.0 or 1.9.0 to look for.

### Breaking

- **`NamespaceId.PhoenixmlDb` (id 9, `https://schemas.phoenixml.dev/2026/db`) is retired.** The
  constant remains, marked `[Obsolete]`, and the registry no longer carries a row for it.

  **If you build with `TreatWarningsAsErrors` and name that constant, this release fails your
  build.** If you read id 9 out of `NamespaceRegistry` you now get nothing back. Both are
  deliberate: the namespace held only `dbxml:metadata`, which has moved.

- **Extension functions now live in `NamespaceId.PhoenixmlFunctions` (id 13),**
  `https://schemas.phoenixml.dev/2026/functions`, conventional prefix `phx`. All six extension
  functions move there — see `PhoenixmlDb.XQuery` 2.0.0.

- **`dbxml` now means only `https://schemas.phoenixml.dev/2026/meta`.** It is no longer
  overloaded between metadata and extension functions.

### Fixed

- **A no-namespace element opened in the ambient default namespace** rather than the empty one.
  An element written with no prefix, inside a scope carrying a default namespace, took that
  namespace instead of none.

## 1.7.0 — 2026-09-10

Minor rather than patch: this adds public API.

### Added

- **`XdmNode.StringValueResolver`** — a supported way for a storage layer to supply a node's
  string value. `NodeReader` takes one too, and that is the part that makes it usable: the
  storage layer never constructs `XdmElement`/`XdmDocument` itself, so an init-only property
  alone would have been a hook nobody outside this assembly could reach. The resolver is supplied
  per reader, runs at most once per node, and caches its result — including the empty string,
  which is a legitimate answer rather than a retry.

- **`XdmNode.StrictStringValue`** (opt-in, default off; also settable via the AppContext switch
  `PhoenixmlDb.Xdm.StrictStringValue`) — raises instead of returning `""` when a node has neither
  a computed string value nor a resolver.

### Why

`XdmElement.StringValue` was `_stringValue ?? string.Empty`, so a node whose value had never been
computed reported exactly what a genuinely empty node reports. Paths that WALK children
(`fn:string`, explicit casts) saw the text; paths that READ the cached value (implicit
atomization) saw `""`. The same predicate returned the right document on its own and `0` inside
`count()`, with no error raised:

    sum(collection()//balance)              Cannot cast '' to xs:double
    count(collection()/c[region='west'])    0, where the predicate alone returns the document

This is the root cause beneath the `fn:sum`/`avg`/`max`/`min` fix shipped in PhoenixmlDb.XQuery —
that treated the symptom without knowing the cause.

`StrictStringValue` ships OFF so no consumer changes behaviour on upgrade. It was measured before
being adopted rather than assumed safe: with it on globally, the only failures across all 516 Xdm
tests were the four asserting the empty-string fallback, and no production path broke. This
repository's own test assemblies now run with it ON, because a strict mode nobody enables catches
nothing.

### Verified

- Xdm.Tests 516/516 and Core.Tests 502/502, on `net8.0` and `net10.0`, with strict mode enabled
- End-to-end against an LMDB store by the phoenixml database repo: **73 pass/13 fail → 85/1**

### Note on release discipline

From this release, `publish` is gated on the test job in CI. Until today every package in this
org could reach nuget.org with a red suite. See `phoenixmldb-xslt/docs/RELEASE-HYGIENE.md`.

## 1.6.7 — 2026-08-24

### Changed

- **The reserved metadata namespace's conventional prefix is now `dbxml`, was `phxm`.** Prefix
  only — the URI is unchanged at `https://schemas.phoenixml.dev/2026/meta`, so the namespace's
  identity, every stored key and every `NamespaceId` are untouched. Metadata keys encode the
  numeric namespace id rather than the URI, so nothing on disk moves.

  Visible in `MetadataProperty.ToString()`, which now renders `dbxml:status` where it rendered
  `phxm:status`, and anywhere a caller declares the prefix in an XQuery prolog. `dbxml` is the
  prefix this project used before the namespace rework, and it reads as what it is.

## 1.6.6 — 2026-08-23

No library changes. Version alignment only, under the policy stated in 1.6.5 below.

The release exists because `PhoenixmlDb.XQuery` and `PhoenixmlDb.Xslt` ship real fixes at
this number, and the family carries one version so a developer can tell at a glance that a
set of packages belongs together. This package is republished unchanged, which is the
accepted cost of that guarantee rather than an oversight.

The one change in the repo since 1.6.5 is to CI, not to the library: the pack job now runs
the tests first. It could previously publish a package built from code whose tests had never
been run in that job.

## 1.6.5 — 2026-08-21

No code changes. Version alignment only.

From this release the engine libraries and the CLI tools that ship on top of them —
`PhoenixmlDb.Core`, `PhoenixmlDb.XQuery`, `PhoenixmlDb.Xslt`, the `xslt` tool and
`phxspec` — carry a single version, so a developer can tell at a glance that a set of
packages belongs together. The versions had drifted to 1.6.0 / 1.6.2 / 1.6.4 / 1.4.10
across the family, and a matching number is easier to reason about than a compatibility
matrix.

The trade is visible right here: this package is republished unchanged to keep the
number aligned. That is deliberate, and it is the accepted cost of the guarantee.

## 1.6.0 — 2026-08-06

Range queries over document metadata, and a typed way to declare the index that serves them.
Additive — nothing from 1.5.0 changes shape.

### `QueryMetadataRangeAsync`

Metadata could be queried for equality but not for order, which left the obvious questions —
everything received since a cutoff, everything with a retry count above a threshold — unable to
use an index even when one existed.

```csharp
// everything received on or after the cutoff
await foreach (var d in container.QueryMetadataRangeAsync(Received, lowerBound: cutoff, upperBound: null))
    Console.WriteLine(d.Name);
```

Either bound may be null for an open-ended range; both null matches every document carrying the
property at all. Ordering follows the property's XDM type rather than its .NET string form, so
dates order chronologically and numbers numerically.

As with equality, a declared index changes how the range is found and never what it finds. An
unindexed container answers the same query by scanning, comparing the same order-preserving
encoding the index walks.

**Two overloads, for a reason worth stating.** The typed overload constrains `T : struct`:

```csharp
IAsyncEnumerable<DocumentInfo> QueryMetadataRangeAsync<T>(
    MetadataProperty<T> descriptor, T? lowerBound, T? upperBound, ...) where T : struct;
```

On an unconstrained `T`, `T?` is a nullability annotation rather than `Nullable<T>`, so a
value-typed property could not express an open-ended range at all — `null` would not compile.
Using `default(T)` for "no bound" was the alternative, and it is a lie the caller cannot detect:
an unbounded range would be indistinguishable from one bounded at `DateTimeOffset.MinValue` or
`0`. The second overload takes an `XdmQName` with `XdmValue?` bounds and covers everything the
first cannot, including `MetadataProperty<string>`.

### `AddMetadataIndex<T>`

```csharp
opts.Indexes.AddMetadataIndex(Received, XdmValueType.DateTime);
```

Takes the qualified name from the property rather than restating it, so an index cannot drift
from the values it is meant to cover. The `XdmQName` overload remains for names with no
declared property.

## 1.5.0 — 2026-08-05

Metadata becomes namespace-qualified end to end. **Breaking**: the metadata surfaces on
`IContainer`, `IWriteTransaction` and `IDocument` change shape, as does `AddMetadataIndex` and the
persisted index-config format.

### Why this is breaking rather than additive

The old surface keyed metadata by a bare string and valued it as `object`. Two applications sharing
a database could not both use a name as ordinary as `status`, and — more seriously — the engine had
no single answer for what a metadata value *was*. A stored value was JSON; an indexed value was
typed XDM. Those are different comparisons, so adding an index could change which documents a query
returned, not merely how quickly it found them. That is not a defect an additive API can fix: the
two encodings had to stop existing, which means the surface that produced them had to go.

### The three-tier surface

Metadata names are now `XdmQName` and values `XdmValue`, exposed at three levels of explicitness:

```csharp
// local name, resolved against the container's default namespace
await container.SetMetadataAsync("invoice.xml", "status", "pending");

// typed descriptor — namespace and CLR type come from the property
await container.SetMetadataAsync("invoice.xml", DcTerms.Creator, "lucas");

// fully explicit
await container.SetMetadataAsync("invoice.xml", qname, XdmValue.From("application/xml"));
```

`ContainerOptions.DefaultMetadataNamespace` sets what unqualified names resolve to, defaulting to
`https://schemas.phoenixml.dev/2026/meta`. Set it to your own application namespace and a common
name such as `status` can no longer collide with another application's.

`GetAllMetadataAsync` returns a `MetadataCollection` rather than
`IReadOnlyDictionary<string, object>`, so a caller can finally separate a namespace from a local
name — the old shape handed back `"ns:name"` as one unsplittable string. `GetMetadataByNamespaceAsync`
is new, and is served by a cursor range over the namespace key prefix rather than by fetching all of
a document's metadata and filtering it.

`DocumentOptions.Metadata` is now `IReadOnlyDictionary<XdmQName, XdmValue>?`.

### Indexes are qualified too

`AddMetadataIndex` takes an `XdmQName`. An index that cannot say *which* `status` it covers is the
same collision in a different place, and — because the store keys by qualified name — a bare-named
index would answer for documents it does not describe. With one key model on both sides, declaring
an index is a pure performance decision.

The persisted index configuration records the namespace alongside the local name. A configuration
written by an earlier version is rejected with an explanatory error rather than reinterpreted:
defaulting the namespace would silently point an index at a different key than the store writes.

### Removed

`IContainer.SetIndexedValuesAsync` is deleted rather than ported. Its default interface
implementation returned a completed task for any implementation without indexing, so a caller could
not distinguish a successful write from a no-op; it also stored its values as a single JSON array
while indexing each element separately. Multi-valued metadata returns as a deliberate feature or
not at all.

### Notes

Two parameter names could not be used as intended: CA1716 rejects `property` and `namespace` on
virtual and interface members because they collide with reserved keywords in other .NET languages.
They are `descriptor` and `namespaceId`. Positional call sites are unaffected.

## 1.4.0 — 2026-08-04

Foundation for typed document metadata: a single conversion boundary between CLR values and XDM, a
registry for well-known namespaces, and typed metadata property descriptors. Additive — no public
API was removed.

### `XdmValue.From<T>` / `To<T>` — one CLR-to-XDM conversion

`XdmValue` gains a single, symmetric conversion pair, replacing ad-hoc per-call-site coercion.

**`To<T>` is strict**, deliberately. The stored `XdmType` must match the requested `T`, with numeric
widening the only implicit conversion; a mismatch throws `InvalidCastException` and an overflowing
narrowing throws `OverflowException`. It does *not* inherit `AsLong()`'s XPath-style coercion, which
parses strings into numbers — correct in an XPath expression, wrong at a typed storage boundary,
where it would let a value round-trip as a different type than it was written as.

**Empty-value semantics are explicit.** `From<T>(null)` produces `Empty`. `To<T>(Empty)` returns
`null` for reference types and `Nullable<V>`, preserving the round-trip, and throws
`InvalidCastException` for non-nullable value types — because `default(long)` is `0`, and silently
returning `0` for an absent value is a lie the caller cannot detect. Note `XdmQName` is a
`readonly record struct` and follows the value-type arm.

### `NamespaceRegistry` — one source for well-known URIs

Well-known namespace URIs and their conventional prefixes now live in one table rather than being
restated at each use, so a URI typo cannot silently create a second namespace.

### Typed metadata: `MetadataProperty<T>`, `MetadataCollection`, vocabularies

`MetadataProperty<T>` is a typed, namespace-qualified property descriptor; `MetadataCollection`
holds resolved values. Ships with `PhxMeta` (engine-reserved: `ContentType`, `Size`) and `DcTerms`
(`Creator`, `Created`, `Title`).

`MetadataProperty<object>` is **rejected in the constructor**. `IsSupportedClrType` returns `true`
for `object` because runtime dispatch in `From` needs it, but a `MetadataProperty<object>` would
defeat the type safety the descriptor exists to provide.

There is no `TryGetValue` on `MetadataCollection` — the nullable `this[XdmQName]` indexer already
expresses absence, and typed access is the `Get<T>` extension method, because C# cannot declare a
generic indexer on a non-generic type.

### Packaging

- Exception stack traces from shipped assemblies no longer embed the absolute build-machine path (a `PathMap` maps the repo root to a repo-relative prefix, so a frame reads `phoenixmldb-core/src/…` instead of a local filesystem path). Line numbers are preserved. Release builds only.
- Release notes are delivered to `dotnet pack` from this file by CI at tag time rather than duplicated in `Directory.Build.props`, removing a source of drift between the two.

## 1.3.0 — 2026-07-27

### XInclude 1.0 (complete): `parse="xml"` + `parse="text"` + `xi:fallback` + XPointer

Adds `PhoenixmlDb.Core.Xml.XIncludeProcessor`, a tree-to-tree pass that expands `<xi:include>` elements (XInclude namespace `http://www.w3.org/2001/XInclude`) in a parsed `XmlDocument` before it is converted to XDM. References resolve through a host-injectable `IXmlResourceResolver`; the default `LocalFileResourceResolver` resolves `file:`/relative URIs only and refuses remote (`http:`/`https:`/UNC) fetches unless `AllowRemote` is set, matching the engine's cautious posture (DTD processing stays prohibited on every reader, including the remote and text paths). The processor honours intervening `xml:base`, recurses into included content, detects cyclic inclusion and a configurable maximum include depth (both fatal), and performs XInclude §4.5 `xml:base`/`xml:lang` fixup (stamped with the reserved `xml` prefix, so the expanded DOM serializes and round-trips cleanly) so included nodes report their origin base URI.

`parse="text"` reads the target and decodes it by the `encoding` attribute → BOM → UTF-8, with `accept`/`accept-language` sent as HTTP headers on the remote (`AllowRemote`) path, and splices it as a text node. `xi:fallback` recovery is implemented per §4.6: a resource error (target unfetchable/unparsable/undecodable) falls back to a single `xi:fallback` child's content — itself XInclude-processed, honouring `xml:base` on the include/fallback; an empty fallback removes the include; absent a fallback it is fatal. `XIncludeException` carries an `XIncludeErrorKind` (`Cyclic`/`MaxDepthExceeded`/`ResourceError`/`MalformedInclude`/`MalformedFallback`/`Unsupported`). Additive only; XInclude is opt-in per document load and no public API was removed (`IXmlResourceResolver.ResolveText` gained `accept`/`acceptLanguage` parameters — a change for custom resolver implementers, pre-release).

**XPointer (completing XInclude 1.0):** an `xi:include`'s `xpointer`/`fragid` now selects a sub-resource via the full W3C XPointer Framework — shorthand (barename resolved via `xml:id`), `element()` (child-sequence), `xmlns()` (prefix binding), and `xpath1()` (XPath 1.0, evaluated by `System.Xml`'s built-in engine) — for both a fetched external target (`href` + `xpointer`) and same-document references (`xpointer`, no `href`, guarded against cyclic self-inclusion and bounded by `MaxIncludeDepth` against mutual recursion). The selected node-set replaces the `xi:include`, with per-element `xml:base`/`xml:lang` fixup; a pointer that selects nothing is a resource error (recoverable via `xi:fallback`), a malformed pointer or an attribute-node selection is fatal, and an unknown scheme part is skipped per the Framework. DTD-declared IDs remain unavailable (the resolver keeps DTD prohibited) — shorthand resolves via `xml:id`. Two documented limitations: for a *deep* selection (a pointer selecting a descendant of the fetched fragment) or a *same-document* selection, the §4.5 `xml:base` stamp uses the target's origin URI rather than folding an `xml:base` declared on an ancestor *above* the selected node within the fragment — this affects only relative-`href` resolution of a further nested include inside such a selection. This closes the last XInclude gap; XPointer is the feature that previously raised an "unsupported" error.

**Resource-safety hardening.** XInclude's threat model is untrusted input, so expansion is now bounded end-to-end against denial-of-service. `XIncludeOptions` gains four budget knobs, all default-on and treating `<= 0` as unlimited: `MaxExpansionDepth` (5000) bounds *every* recursive descent — the tree walk, the fallback-recovery chain, and same-document XPointer re-expansion — closing the gap where only the successful-fetch include stack was counted and any other recursion could `StackOverflow` the host; `MaxExpandedNodes` (10,000,000) caps total produced nodes so a `2ⁿ` same-document blow-up fails fatally instead of exhausting memory; `MaxResourceBytes` (64 MiB, on `LocalFileResourceResolver`) caps any single fetched resource, streaming-capped even when a remote response omits or misstates `Content-Length`; and `MaxXPathEvalMilliseconds` (5000) bounds each `xpath1()` evaluation. A depth/node/time breach raises the new fatal `XIncludeErrorKind.LimitExceeded` (not fallback-eligible); an oversized resource stays a fallback-eligible `ResourceError`. Because the generous default depth is far higher than a normal ~1 MiB thread stack survives on the frame-heavy fallback path, the whole expansion runs on a dedicated large-stack worker thread so the guard is genuinely reachable — the process throws a catchable exception rather than crashing. A fatal `XIncludeException` leaves the input document in an undefined state; callers must discard it. Additive only — no public API removed; the new options default to the bounds above.

### XML parser hardening & XDM correctness

The primary source-document parser (`XmlDocumentParser`) is hardened against untrusted input and corrected against the XDM data model:
- **Deep-nesting stack safety.** Element parsing recurses per nesting level; a deeply nested document (which `XmlReader` itself reads iteratively) could overflow the native thread stack — an uncatchable `StackOverflowException`. The recursion is now guarded with `RuntimeHelpers.EnsureSufficientExecutionStack()`, so a pathologically deep document raises a catchable exception before the stack is exhausted.
- **Internal-entity expansion cap.** All parse overloads now set `MaxCharactersFromEntities` (1,000,000), matching the sibling parsers, so a billion-laughs document cannot expand unboundedly into memory.
- **Adjacent character-data coalescing.** `XmlReader` splits character data at CDATA and entity boundaries; the parser now merges a run of consecutive Text/CDATA events into a single text node, honouring the XDM "no two consecutive text nodes" invariant (elements, comments, and PIs still break a run). Behaviour is preserved for every existing case.

## 1.2.2 — 2026-07-08

### Store-global tree ordinal for document order

Adds `XdmNode.TreeOrdinal` (a settable `ulong`, default 0) together with `XdmNode.CompareDocumentOrder(a, b)` and `XdmNode.DocumentOrderKey`, defining XDM document order as the pair `(TreeOrdinal, Id)`. `Id` (`NodeId`) is unique only within a single node store, so nodes drawn from independently-parsed sources could share an id; the tree ordinal groups nodes by their originating tree with a store-global counter, restoring a total, consistent order and a reliable identity key. The default of 0 leaves any node constructed without a store comparing purely by `Id`, so existing single-source ordering is unchanged. Additive only — no public API removed.

## 1.2.1 — 2026-07-07

### Linear string-value computation for large elements

String-value computation of large elements is now linear. The XML parser maintains an internal id-to-node index alongside its flat node list, so resolving each child while building an element's string value is a dictionary lookup instead of a per-child linear scan of every parsed node. Building the string value of an element with many children (and setting document-level child parents) no longer scales quadratically. Behavior is unchanged and no public API was removed.

## 1.2.0 — 2026-06-27

### Proleptic-Gregorian date arithmetic on `XsDate` / `XsDateTime`

Adds `AddMonths`, `AddDays`, and `Add(TimeSpan)` to `XsDate` and `XsDateTime`. These compute on the proleptic Gregorian calendar — correct across the year 1 / year 0 / negative-year boundary — using the existing `ExtendedYear` carrier rather than the underlying `DateOnly`/`DateTimeOffset`, which floor at year 1 and would overflow. Month arithmetic clamps the day to the target month's length; day and time arithmetic convert through a continuous day number (Howard Hinnant's `days_from_civil`/`civil_from_days`) so results below year 1 land on the right calendar date. A result year outside .NET's 1–9999 range is preserved in `ExtendedYear`. Additive only — no existing behavior changes and no public API removed.

## 1.1.9 — 2026-06-16

### Shared character escaper for output serialization

Adds `PhoenixmlDb.Xdm.Serialization.CharacterEscaper`, the single source of serialized-output character escaping (XML text, XML attribute, and the JSON per-character escape rules) shared by the XSLT and XQuery engines. It is `internal`, reaching both engines via the existing `InternalsVisibleTo`. The XSLT engine had grown one canonical copy internally; this lifts it to Core so the XQuery engine escapes identically, ending the divergence where attribute-value whitespace was escaped on some paths but not others. No public API change.

## 1.1.8 — 2026-06-13

### Fix: `XsTypedInteger` implements `IConvertible`

Derived integer types (`xs:long`, `xs:int`, `xs:short`, …) are carried as `XsTypedInteger`, which previously did not implement `IConvertible`. Any consumer routing such a value through `Convert.ToDouble` / `Convert.ToDecimal` / `Convert.ToInt64` got an `InvalidCastException`. The wrapper now delegates `IConvertible` to its underlying `long` (`ToDecimal`/`ToInt64` exact), so numeric operators and aggregate functions in PhoenixmlDb.XQuery 1.4.4 work over derived integer types. No API surface change.

## 1.1.7 — 2026-06-09

### Fix: restore binary compatibility for `XdmElement.Empty*` accessors

1.1.6 changed `EmptyAttributes`, `EmptyChildren`, and `EmptyNamespaceDeclarations`
from expression-bodied properties to `public static readonly` fields. The cache
behavior was correct, but **this was a binary-breaking change**: existing
consumers compiled against 1.1.5 (most notably `PhoenixmlDb.XQuery 1.4.x`)
invoke the `get_EmptyAttributes()` method, which no longer exists. Calls
throw `MissingMethodException` at runtime.

1.1.7 keeps the perf win — `ImmutableArray<T>.Empty` is boxed exactly once at
type init into a `private static readonly` field — and restores the original
property surface that consumers expect:

```csharp
private static readonly IReadOnlyList<NodeId> s_emptyAttributes = ImmutableArray<NodeId>.Empty;
public static IReadOnlyList<NodeId> EmptyAttributes => s_emptyAttributes;
```

**Anyone who already pinned 1.1.6 should upgrade.**

## 1.1.6 — 2026-06-09 (binary-breaking, do not use — see 1.1.7)

### Perf: `XdmElement.Empty*` accessors cached as static fields

`XdmElement.EmptyAttributes`, `EmptyChildren`, and `EmptyNamespaceDeclarations`
were expression-bodied properties returning `ImmutableArray<T>.Empty`. Because
the property return type is `IReadOnlyList<T>` and `ImmutableArray<T>` is a
struct, every read boxed the struct into a fresh heap object that wraps the
empty array. Switched to `public static readonly IReadOnlyList<T> = ImmutableArray<T>.Empty`
so the box happens exactly once at type init and all subsequent reads return
the same reference.

Surfaced while profiling PhoenixmlDb.Xslt streaming-identity (1M items): the
two `ImmutableArray<>` boxes accounted for a large share of remaining streaming
allocation after the per-element pool work. No behavior change; existing
callers continue to work because the type and value of the static remain
`IReadOnlyList<NodeId>` / `IReadOnlyList<NamespaceBinding>`.

## 1.1.5 — 2026-05-23

### Fix: `XdmAttribute.TypeAnnotation` populated from schema validation

Element-level `TypeAnnotation` was wired in 1.1.4 (PR #59 — "populate
XdmElement/XdmAttribute.TypeAnnotation from XSD SchemaInfo") but the
attribute path actually only set the element annotation. Schema-validated
attributes arrived downstream still tagged `xs:untypedAtomic` regardless
of their XSD declaration.

`XmlDocumentParser.Parse(reader, documentUri, schemas)` now reads
`reader.SchemaInfo.MemberType` / `SchemaInfo.SchemaType` while positioned
on each attribute and resolves the result through the existing
`ResolveSchemaTypeAnnotation` helper. The non-schema-aware code path is
unaffected (SchemaInfo is null for non-validating readers, so the
fallback to `UntypedAtomic` kicks in).

Unblocks the schema-aware XQuery construction work
(`Constr-cont-constrmod-9/10` and related QT3 tests).

## 1.1.4 — 2026-05-22

### New: `XdmElement.TypeAnnotation` and `XdmAttribute.TypeAnnotation` from XSD SchemaInfo (PR #59)

Schema-validated documents loaded via `XdmDocumentStore.LoadFromStringWithSchema`
now carry XSD type annotations on element nodes. `XmlDocumentParser` reads
`reader.SchemaInfo.MemberType` / `SchemaInfo.SchemaType` while positioned on
each element and resolves through a `ResolveSchemaTypeAnnotation` helper.

Also multi-targets `net8.0;net10.0`.

## 1.1.3 — 2026-05-15

### New: `XsTypedInteger` wrapper for XSD integer subtype identity

Adds `XsTypedInteger` to carry XSD `integer` and its subtypes (`long`, `int`,
`short`, `byte`, `nonNegativeInteger`, etc.) through the XDM type system with
their original declared type preserved, enabling correct `instance of xs:long`
and similar type-identity checks.

## 1.1.2 — 2026-05-12

### New: `XdmSequence` — public wire-format for chaining transformations

A typed, ordered, store-carrying sequence wrapper. Engines (XSLT, XQuery)
return their typed results wrapped in an `XdmSequence`, and accept one as
input to chain transformations without serializing through XML markup.

For pure-atomic sequences `Store` is null and the value is fully
self-contained. For sequences containing `XdmNode` items, `Store` carries
the backing `INodeStore` so the receiving engine can navigate the source's
children. The store is typed as `object?` to keep `PhoenixmlDb.Core`
independent of engine-specific node-store implementations; engines
downcast to their concrete type (e.g. `XdmInMemoryStore` from
`PhoenixmlDb.Xslt`).

API surface:

- `XdmSequence.Empty` — the empty sequence singleton.
- `XdmSequence.Of(item)` — single-atomic wrapper.
- `XdmSequence.OfAtomics(items…)` — atomic-only sequence; rejects nodes.
- `XdmSequence.OfNode(node, store)` — single node + matching store.
- `XdmSequence.OfNodes(store, nodes…)` — multiple nodes sharing a store.
- `XdmSequence.FromEngineResult(items, store)` — for engine implementers.
- `IReadOnlyList<object?>` interface (Count, indexer, enumeration).
- Saxon-style accessors: `Head`, `Tail`, `IsEmpty`, `IsSingleNode`, `AsSingleNode()`.

Required by `PhoenixmlDb.Xslt 1.3.7` for the new
`TransformAsync(XdmSequence)` / `TransformToSequenceAsync` overloads.

## 1.1.1 — 2026-05-09

### Added
- `IContainer.QueryAsync(string, IReadOnlyDictionary<string,object>?, Predicate<string>?, CancellationToken)` overload accepts a document-name predicate to scope the query to a subset of the container. The 3-argument overload remains; the new one is a default interface method (DIM) that delegates to the unfiltered version when the implementer doesn't override.

### Why
Embedded hosts that store sidecar / system documents alongside user documents (notably the EPS server's `_eps_meta.json` metadata sidecar) need a way to hide them from user-issued XQuery without filtering result items after the fact. Per-document query iteration would otherwise visit the sidecar, evaluate the user's query against it, and return spurious extra items (e.g. `0` from `sum(())` aggregates). The new overload lets adapters pass `name => name != "<sidecar>"` and the iteration skips the sidecar before parse/load.

### Compatibility
Additive. Existing 3-argument callers compile and link unchanged. Existing implementers (only `PhoenixmlDb.Storage.Container` ships against this interface today) inherit the default implementation, which preserves the legacy unfiltered behavior.

## 1.1.0 — 2026-05-08

### Added
- `XdmNode.SourceLine` and `XdmNode.SourceColumn` (1-based; 0 = no source position).
- `XmlDocumentParser` populates source positions from `IXmlLineInfo` for elements, attributes, text, comments, and processing instructions.

### Compatibility
- Additive change — existing consumers (PhoenixmlDb.XQuery, PhoenixmlDb.Xslt, downstream NuGet packages) compile and run unchanged. The new fields default to 0; consumers that don't read them are unaffected.
- XQuery and XSLT packages do **not** need rebuilds for 1.1.0; they remain compatible with 1.0.30 binaries. New consumers that want source positions take 1.1.0.

### Known limitations
- Source positions are parse-time only. Round-trip via `Save` does not refresh them; the in-memory positions reflect the original parsed layout.
- Editor mutation helpers (`Rename`, `SetValue`, `Insert`) copy original positions to mutated nodes via C# object initializers. Logically correct until save+reparse.

---

## 1.0.29 (2026-04-30)

> Note: 1.0.26, 1.0.27, and 1.0.28 are content-equivalent placeholder versions on NuGet —
> they were each published from this same source ahead of the formal release. Resume
> shipping from 1.0.29.

### Features
- **DTD/XSD ID and IDREF type detection**: `XmlDocumentParser` now parses with DTD validation enabled (instead of `DtdProcessing.Ignore`) to detect `ID`, `IDREF`, and `IDREFS` attribute types. For XSD validation, a new `Parse(TextReader, string?, XmlSchemaSet)` overload populates type information from schema. DTD type info is read via reflection on the internal `SchemaType` property (the public `SchemaInfo` returns null for DTD validation).
- **`XdmAttribute.IsIdRef` property**: Indicates whether an attribute is declared as `IDREF` or `IDREFS` in the DTD or XSD schema. Enables `fn:idref()` XPath function support.
- **`XdmElement.IsIdContent` property**: Indicates whether an element's simple-content type is `xs:ID` or derived from `xs:ID` by restriction. Populated during XSD schema validation. Enables `fn:id()` and `fn:element-with-id()` to locate elements by typed content.

### Fixes
- **`QName.PrefixedName` empty prefix handling**: `PrefixedName` now checks `string.IsNullOrEmpty(Prefix)` instead of `Prefix is null`, preventing `:localName` output when prefix is empty string.

### Validation
- **Duration validation**: `xs:duration`, `xs:dayTimeDuration`, and `xs:yearMonthDuration` now reject invalid lexical forms (empty `P`, bare `T`, `H`/`S` without `T`).
- **Date/time validation**: `xs:time` and `xs:date` parsing validates per XML Schema spec.
- **Duration arithmetic**: `yearMonthDuration` multiply now rounds half toward positive infinity per spec.

## 1.0.0 (2026-03-20)

Initial release: Core types, XDM data model, and interfaces for PhoenixmlDb document database.
