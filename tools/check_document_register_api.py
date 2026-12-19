"""Drive the document routes and the scan gate through the API with the scanner stand-in."""

from __future__ import annotations

import base64
import io
import zipfile
from collections.abc import Callable
from uuid import uuid4

from preview_client import PreviewClient, initial_frame
from preview_fixture import blank_agreement_pdf, trade_booking
from scanner_stand_in import DETECTION, MARKER, ScannerStandIn

GRANTS = (
    "ReadTrades",
    "ManageAgreements",
    "ReadAgreementDocuments",
    "FileTermSheets",
    "ReadTermSheets",
)
UNAVAILABLE = "document_scanner_unavailable"
RELATIONSHIPS = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/"
WORD = "application/vnd.openxmlformats-officedocument.wordprocessingml."


def synthetic_document(*, macro: bool = False) -> bytes:
    """Build a minimal packaged word-processor document, optionally carrying a macro project."""
    extra = (
        '<Default Extension="bin" ContentType="application/vnd.ms-office.vbaProject"/>'
        if macro
        else ""
    )
    types = (
        '<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">'
        '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
        f'<Default Extension="xml" ContentType="application/xml"/>{extra}'
        f'<Override PartName="/word/document.xml" ContentType="{WORD}document.main+xml"/></Types>'
    )
    relationship = f'<Relationship Id="rId1" Type="{RELATIONSHIPS}officeDocument" Target="word/document.xml"/>'
    main = "http://schemas.openxmlformats.org/wordprocessingml/2006/main"
    body = f'<w:document xmlns:w="{main}"><w:body><w:p><w:r><w:t>Synthetic term sheet</w:t></w:r></w:p></w:body></w:document>'
    package = io.BytesIO()
    with zipfile.ZipFile(package, "w", zipfile.ZIP_DEFLATED) as archive:
        archive.writestr("[Content_Types].xml", types)
        archive.writestr(
            "_rels/.rels",
            f'<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">{relationship}</Relationships>',
        )
        archive.writestr("word/document.xml", body)
        if macro:
            archive.writestr("word/vbaProject.bin", b"synthetic")
    return package.getvalue()


def run_checks(
    url: str, query: Callable[[str], str], manifest: dict, scanner: ScannerStandIn
) -> None:
    """Qualify uploads, downloads and refusals as a contracts officer and as a trade reader."""
    catalog = manifest["catalogId"]
    for permission in GRANTS:
        query(
            f"INSERT INTO security.role_permissions SELECT id,'{permission}' FROM security.roles "
            "WHERE code='market_data_editor' ON CONFLICT DO NOTHING;"
        )
    officer = PreviewClient(url)
    officer.bootstrap()
    officer.call("profile", {"profile": "editor"})
    reader = PreviewClient(url)
    reader.bootstrap()
    reader.call("profile", {"profile": "trader"})
    snapshot = initial_frame(officer.call("workspace"), "2020-12-18")["id"]
    party = trade_booking()

    def stored() -> int:
        return int(
            query(f"SELECT count(*) FROM desk.documents WHERE catalog_id='{catalog}';")
        )

    def encoded(content: bytes) -> str:
        return base64.b64encode(content).decode()

    def agreement(code: str, content: bytes) -> dict:
        return {
            **party,
            "kind": "agreement",
            "code": code,
            "name": "Synthetic scanned master",
            "agreementType": "gas_master",
            "products": ["physical_gas"],
            "effectiveAt": "2020-12-01T00:00:00Z",
            "validTo": None,
            "status": "executed",
            "procedure": "written",
            "provisions": "",
            "filename": "executed.pdf",
            "pdf": encoded(content),
            "expectedRevision": 0,
        }

    def term_sheet(title: str, content: bytes) -> dict:
        return {
            **party,
            "action": "file",
            "class": "term_sheet",
            "title": title,
            "documentDate": "2020-12-10",
            "filename": "sheet.pdf",
            "content": encoded(content),
            "links": [],
        }

    def command(record: dict) -> dict:
        return {"operationId": str(uuid4()), "record": record}

    def refusal(path: str, body: dict, code: str, status: int = 422) -> dict:
        answer = officer.call(path, body, expected=status)
        assert answer["code"] == code, answer
        return answer

    # The agreement upload passes the same gate as a filed document.
    before = stored()
    clean = blank_agreement_pdf() + b"\n% scanned master\n"
    master = officer.call("desk/agreement", command(agreement("scanned_master", clean)))
    assert stored() == before + 1 and scanner.scanned == 1
    flagged = clean + MARKER
    refusal(
        "desk/agreement",
        command(agreement("flagged_master", flagged)),
        "document_detected",
    )
    refusal(
        "documents/file",
        command(term_sheet("Flagged sheet", flagged)),
        "document_detected",
    )
    assert stored() == before + 1, "A detection stores nothing"
    receipts = query(
        f"SELECT verdict||':'||engine||':'||coalesce(detection,'') FROM desk.scan_receipts WHERE catalog_id='{catalog}' "
        "AND engine='PreviewStandIn' ORDER BY scanned_at;"
    ).splitlines()
    assert receipts == [
        "clean:PreviewStandIn:",
        f"detected:PreviewStandIn:{DETECTION}",
        f"detected:PreviewStandIn:{DETECTION}",
    ], receipts
    print(
        "PASS an upload is stored only after a clean scan; a detection is recorded and nothing is stored",
        flush=True,
    )

    # A scanner that does not answer refuses every upload the same way, stored bytes or not, and leaves no outcome.
    sheet = blank_agreement_pdf() + b"\n% synthetic term sheet\n"
    retried = command(term_sheet("Synthetic winter strip", sheet))
    scanner.answering = False
    try:
        for body in (retried, command(term_sheet("Bytes already stored", clean))):
            assert (
                "not stored"
                in refusal("documents/file", body, UNAVAILABLE, 503)["message"]
            )
        refusal(
            "desk/agreement",
            command(agreement("outage_master", clean)),
            UNAVAILABLE,
            503,
        )
    finally:
        scanner.answering = True
    assert stored() == before + 1
    filed = officer.call("documents/file", retried)
    assert filed["reference"] == "TS-000001" and filed == officer.call(
        "documents/file", retried
    )
    # A recorded operation is answered from its outcome without a scan; a caller who may not file is refused before one.
    scans = scanner.scanned
    scanner.answering = False
    try:
        assert officer.call("documents/file", retried) == filed
    finally:
        scanner.answering = True
    assert (
        reader.call(
            "documents/file", command(term_sheet("Reader's sheet", sheet)), expected=403
        )["code"]
        == "desk_denied"
    )
    reader.call(
        "desk/agreement", command(agreement("reader_master", clean)), expected=403
    )
    assert scanner.scanned == scans
    print(
        "PASS a scanner outage refuses every upload alike, and the same request succeeds once it is back",
        flush=True,
    )

    # The register, a document's details and the one download path.
    view = {"snapshotId": snapshot}
    listing = officer.call(
        "documents/register", {**view, "filter": {"classes": ["term_sheet"]}}
    )
    assert [row["reference"] for row in listing["rows"]] == ["TS-000001"] and listing[
        "rows"
    ][0]["scan"]["engine"] == "PreviewStandIn"
    files = officer.call(
        "documents/register",
        {**view, "filter": {"classes": ["agreement_file"], "text": "scanned"}},
    )["rows"]
    assert [row["id"] for row in files] == [master["id"]]
    download = officer.call(
        "documents/download", {**view, "source": "record", "id": filed["id"]}
    )
    assert (
        base64.b64decode(download["content"]) == sheet
        and download["filename"] == "sheet.pdf"
        and download["scan"]["state"] == "clean"
    )
    details = officer.call(
        "documents/details", {**view, "source": "record", "id": filed["id"]}
    )
    assert (
        len(details["downloads"]) == 1
        and details["downloadsComplete"]
        and details["byteSize"] == len(sheet)
    )
    assert reader.call("documents/register", {**view, "filter": {}}) == {
        "working": True,
        "classes": [],
        "rows": [],
    }
    for path in ("documents/details", "documents/download"):
        assert (
            reader.call(
                path, {**view, "source": "record", "id": filed["id"]}, expected=403
            )["code"]
            == "desk_denied"
        )
    duplicate = refusal(
        "documents/file",
        command(term_sheet("Another title", sheet)),
        "desk_document_filed",
        409,
    )
    assert "TS-000001" in duplicate["message"], duplicate
    print(
        "PASS the register lists, details and downloads a filed document, and a second filing names the first",
        flush=True,
    )

    # A file stored before the gate is scanned at its first download; with no scanner it is not handed over.
    old = blank_agreement_pdf() + b"\n% stored before the gate\n"
    query(f"""BEGIN;ALTER TABLE desk.documents DISABLE TRIGGER scanned_content;
INSERT INTO desk.documents VALUES('{catalog}',sha256(decode('{old.hex()}','hex')),decode('{old.hex()}','hex'));
ALTER TABLE desk.documents ENABLE TRIGGER scanned_content;
INSERT INTO trading.publications SELECT '{catalog}',max(publication_order)+1,pg_current_xact_id() FROM trading.publications WHERE catalog_id='{catalog}';
INSERT INTO desk.agreements SELECT a.catalog_id,gen_random_uuid(),'earlier_master',1,a.legal_entity_id,a.legal_entity_revision,a.counterparty_id,
 a.counterparty_revision,'Synthetic earlier master',a.agreement_type,a.products,a.effective_at,a.valid_to,a.status,a.procedure,a.provisions,'earlier.pdf',
 sha256(decode('{old.hex()}','hex')),a.actor_id,(SELECT max(publication_order) FROM trading.publications WHERE catalog_id='{catalog}'),sha256('earlier')
 FROM desk.agreements a WHERE(a.catalog_id,a.id)=('{catalog}','{master["id"]}');
COMMIT;""")
    earlier = officer.call(
        "documents/register", {**view, "filter": {"text": "earlier"}}
    )["rows"][0]
    assert earlier["scan"] == {"state": "not_scanned"}
    request = {**view, "source": "agreement", "id": earlier["id"]}
    scanner.answering = False
    try:
        assert (
            officer.call("documents/download", request, expected=503)["code"]
            == UNAVAILABLE
        )
    finally:
        scanner.answering = True
    assert officer.call("documents/details", request)["downloads"] == [], (
        "A refused download is not a download"
    )
    first = officer.call("documents/download", request)
    assert (
        base64.b64decode(first["content"]) == old
        and first["scan"]["state"] == "clean"
        and first["scan"]["engine"] == "PreviewStandIn"
    )
    scans = scanner.scanned
    officer.call("documents/download", request)
    assert scanner.scanned == scans, (
        "A file with a receipt is not scanned again to be read"
    )
    assert len(officer.call("documents/details", request)["downloads"]) == 2
    print(
        "PASS a file stored before the gate is scanned at its first download and withheld while the scanner is down",
        flush=True,
    )

    # A file whose latest scan reported a detection is handed over only with the reader's acknowledgement.
    query(
        f"INSERT INTO desk.scan_receipts SELECT '{catalog}',gen_random_uuid(),sha256(decode('{sheet.hex()}','hex')),'pdf',{len(sheet)},"
        f"'PreviewStandIn','1','later signatures','detected','{DETECTION}',clock_timestamp(),actor_id,pg_current_xact_id() "
        f"FROM desk.document_records WHERE catalog_id='{catalog}' LIMIT 1;"
    )
    wanted = {**view, "source": "record", "id": filed["id"]}
    before_downloads = len(officer.call("documents/details", wanted)["downloads"])
    held = officer.call("documents/download", wanted)
    assert (
        held["needsAcknowledgement"]
        and held["content"] is None
        and held["scan"]["detection"] == DETECTION
    )
    assert (
        len(officer.call("documents/details", wanted)["downloads"]) == before_downloads
    ), "Nothing is handed over or recorded yet"
    handed = officer.call(
        "documents/download", {**wanted, "acknowledgeDetection": True}
    )
    assert (
        base64.b64decode(handed["content"]) == sheet
        and not handed["needsAcknowledgement"]
    )
    assert (
        len(officer.call("documents/details", wanted)["downloads"])
        == before_downloads + 1
    )
    print(
        "PASS a file with a detection is handed over and recorded only after the reader acknowledges it",
        flush=True,
    )

    # A packaged office file is validated from its content, scanned and stored for the kinds that admit one.
    document = synthetic_document()
    working = {
        **term_sheet("Synthetic working copy", document),
        "filename": "working.docx",
    }
    stored_before, scans = stored(), scanner.scanned
    copy = officer.call("documents/file", command(working))
    got = officer.call(
        "documents/download", {**view, "source": "record", "id": copy["id"]}
    )
    assert (
        base64.b64decode(got["content"]) == document
        and got["filename"] == "working.docx"
    )
    assert stored() == stored_before + 1 and scanner.scanned == scans + 1
    macros = refusal(
        "documents/file",
        command({**working, "content": encoded(synthetic_document(macro=True))}),
        "desk_document_content",
    )
    assert "macros" in macros["message"], macros
    refusal(
        "documents/file",
        command({**working, "filename": "working.xlsx"}),
        "desk_document_content",
    )
    refusal(
        "documents/file",
        command({**working, "filename": "working.docm"}),
        "desk_document",
    )
    refusal(
        "documents/file",
        command(
            {**working, "content": encoded(clean + document), "filename": "both.pdf"}
        ),
        "desk_document",
    )
    refusal(
        "desk/agreement",
        command({**agreement("office_master", document), "filename": "executed.docx"}),
        "desk_document",
    )
    assert stored() == stored_before + 1 and scanner.scanned == scans + 1, (
        "A refused file is neither scanned nor stored"
    )
    print(
        "PASS a macro-free document is validated, scanned and stored; macros, a wrong extension, a PDF with an archive and an office agreement file are refused unscanned",
        flush=True,
    )

    # The largest admitted file passes the route's body limit; one byte more is refused before it is scanned.
    large = (
        blank_agreement_pdf()
        + b"\n%"
        + b"0" * (8 * 1024 * 1024 - len(blank_agreement_pdf()) - 2)
    )
    assert len(large) == 8 * 1024 * 1024
    assert (
        officer.call(
            "documents/file",
            command(term_sheet("Largest synthetic sheet", large)),
            timeout=60,
        )["reference"]
        == "TS-000003"
    )
    scans = scanner.scanned
    refusal(
        "documents/file",
        command(term_sheet("Too large", large + b"0")),
        "desk_document",
    )
    refusal(
        "documents/file",
        command({**term_sheet("Not a PDF", b"PK\x03\x04" + b"0" * 64)}),
        "desk_document",
    )
    assert scanner.scanned == scans
    print(
        "PASS an 8 MiB PDF is stored, and a larger file or another kind is refused before any scan",
        flush=True,
    )
