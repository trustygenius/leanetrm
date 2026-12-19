"""Exercise the document register, its scan gate and its authority in a disposable desk."""

import base64
import hashlib
import json
from collections.abc import Callable
from uuid import UUID, uuid4

from check_booked_side_programs import runtime_query
from check_reference_editing import main
from preview_fixture import (
    blank_agreement_pdf,
    clean_scan,
    trade_booking,
    trading_fixture,
)

EFFECTIVE = "2020-12-01T00:00:00Z"
GRANTS = {
    # Contracts and confirmations staff, a term-sheet filer, and a trade reader with no document permission.
    "market_data_editor": (
        "ReadTrades",
        "ManageAgreements",
        "ReadAgreementDocuments",
        "FileTermSheets",
        "ReadTermSheets",
        "ConfirmBilateralTrades",
        "ReadConfirmationDocuments",
    ),
    "market_data_approver": (
        "ReadTrades",
        "ReadTradeParties",
        "ManageCounterpartyCredit",
        "FileTermSheets",
        "ReadTermSheets",
    ),
}


def pdf(marker: str) -> bytes:
    """Return a distinct synthetic PDF."""
    return blank_agreement_pdf() + f"\n% {marker}\n".encode()


def fields(**values: object) -> dict[str, object]:
    """Return the named members of one JSON command."""
    return values


def checks(query: Callable[[str], str], manifest: dict) -> None:
    """Run the register's acceptance cases against one migrated database."""
    catalog = manifest["catalogId"]
    query(trading_fixture(catalog, bilateral_products=[]))
    party = trade_booking()
    for role, permissions in GRANTS.items():
        for permission in permissions:
            query(
                f"INSERT INTO security.role_permissions SELECT id,'{permission}' FROM security.roles "
                f"WHERE code='{role}' ON CONFLICT DO NOTHING;"
            )

    def run(sql: str, who: str) -> str:
        return runtime_query(query, manifest, sql, profile=who)

    def call(
        function: str, who: str, *arguments: object, scanned: bytes | None = None
    ) -> dict:
        values = ",".join(
            "'"
            + (json.dumps(a) if isinstance(a, dict) else str(a)).replace("'", "''")
            + "'"
            for a in arguments
        )
        # The receipt names the kind the offered filename states, as the API's would after validating the content.
        named = next(
            (
                a["filename"]
                for a in arguments
                if isinstance(a, dict) and a.get("filename")
            ),
            "paper.pdf",
        )
        scan = (
            clean_scan(catalog, scanned, named.rsplit(".", 1)[-1].lower())
            if scanned is not None
            else ""
        )
        return json.loads(
            run(
                f"{scan}SELECT desk.{function}('{catalog}',{values});", who
            ).splitlines()[-1]
        )

    def refused(work: Callable[[], object], code: str) -> None:
        try:
            work()
        except RuntimeError as error:
            assert code in str(error), str(error)
        else:
            raise AssertionError("Expected refusal: " + code)

    def file(
        who: str,
        content: bytes,
        scan: bool = True,
        operation: UUID | None = None,
        /,
        **body: object,
    ) -> dict:
        command = {
            "action": "file",
            "filename": "paper.pdf",
            "content": base64.b64encode(content).decode(),
            "links": [],
            **body,
        }
        for key in (
            "legalEntityId",
            "legalEntityRevision",
            "counterpartyId",
            "counterpartyRevision",
        ):
            command.setdefault(key, None)
        return call(
            "file_document",
            who,
            operation or uuid4(),
            command,
            scanned=content if scan else None,
        )

    def change(
        who: str,
        action: str,
        record: str,
        expected: int,
        content: bytes | None = None,
        /,
        **body: object,
    ) -> dict:
        command = fields(
            action=action, recordId=record, expectedRevision=expected, **body
        )
        if content is not None:
            command.update(
                filename=body.get("filename", "paper.pdf"),
                content=base64.b64encode(content).decode(),
            )
        return call("file_document", who, uuid4(), command, scanned=content)

    def register(who: str, **filters: object) -> dict:
        return call("document_register", who, filters)

    def content(
        who: str, source: str, identifier: str, *, acknowledged: bool = False
    ) -> bytes:
        read = f"desk.document_content('{catalog}','{source}','{identifier}',true,{acknowledged})"
        return bytes.fromhex(run(f"SELECT encode(content,'hex') FROM {read};", who))

    # An executed agreement, credit and three admitted trades under it.
    agreement_file = blank_agreement_pdf()
    agreement = fields(
        **party, kind="agreement", code="gas_master", name="Synthetic bilateral master", agreementType="gas_master",
        products=["physical_gas"], effectiveAt=EFFECTIVE, validTo=None, status="executed", procedure="oral",
        provisions="Synthetic delivery provisions", filename="executed.pdf",
        pdf=base64.b64encode(agreement_file).decode(), expectedRevision=0,
    )  # fmt: skip
    refused(
        lambda: call("record", "editor", uuid4(), agreement), "desk_document_unscanned"
    )
    master = call("record", "editor", uuid4(), agreement, scanned=agreement_file)
    credit = fields(
        **party, kind="credit", product="physical_gas", effectiveAt=EFFECTIVE, validTo="2099-01-01",
        status="approved", reason="Approved synthetic desk", expectedRevision=0,
    )  # fmt: skip
    clearance = call("record", "approver", uuid4(), credit)
    book = "d1000000-0000-0000-0000-000000000001"
    trades = [str(uuid4()) for _ in range(3)]
    human = (
        f"(SELECT m.principal_id FROM security.workspace_memberships m JOIN security.principals h ON h.id=m.principal_id "
        f"WHERE(m.tenant_id,m.workspace_id)=('{manifest['tenantId']}','{manifest['workspaceId']}') AND h.kind='human' LIMIT 1)"
    )
    for trade in trades:
        query(f"""BEGIN;
INSERT INTO trading.publications SELECT '{catalog}',max(publication_order)+1,pg_current_xact_id() FROM trading.publications WHERE catalog_id='{catalog}';
INSERT INTO trading.trades SELECT '{catalog}','{trade}','{book}','{uuid4()}',{human},'{{}}',max(publication_order),'{EFFECTIVE}'
 FROM trading.publications WHERE catalog_id='{catalog}';
INSERT INTO desk.admissions SELECT '{catalog}','{trade}',1,'{book}','physical_gas','{master["id"]}','{clearance["id"]}','{manifest["revisionId"]}',
 '{EFFECTIVE}','{EFFECTIVE}',(SELECT max(publication_order) FROM trading.publications WHERE catalog_id='{catalog}'),NULL;
COMMIT;""")
    print(
        "PASS the content store refuses an agreement file without a clean scan in the same transaction",
        flush=True,
    )

    # Filing, the same fact twice, and what the same-fact key ignores.
    sheet = pdf("term sheet one")
    terms = fields(
        **{"class": "term_sheet"},
        title="Synthetic winter strip",
        documentDate="2020-11-20",
        **party,
    )
    refused(lambda: file("approver", sheet, False, **terms), "desk_document_unscanned")
    # The receipt must be clean, name these exact bytes and belong to the storing transaction.
    run(clean_scan(catalog, sheet), "approver")
    refused(lambda: file("approver", sheet, False, **terms), "desk_document_unscanned")
    other_bytes = clean_scan(catalog, pdf("other bytes"))
    wrong_size = clean_scan(catalog, sheet + b"0").replace(
        hashlib.sha256(sheet + b"0").hexdigest(), hashlib.sha256(sheet).hexdigest()
    )
    detected = (
        clean_scan(catalog, sheet)
        .replace('"clean"', '"detected"')
        .replace('"detection": null', '"detection": "Synthetic"')
    )
    for statement in (other_bytes, wrong_size, detected):
        command = {
            "action": "file",
            "filename": "paper.pdf",
            "content": base64.b64encode(sheet).decode(),
            "links": [],
            **terms,
        }
        stored = f"SELECT desk.file_document('{catalog}','{uuid4()}','{json.dumps(command)}'::jsonb);"
        refused(
            lambda statement=statement, stored=stored: run(
                statement + stored, "approver"
            ),
            "desk_document_unscanned",
        )
    request = uuid4()
    first = file("approver", sheet, True, request, **terms)
    assert first["reference"] == "TS-000001" and first["revision"] == 1, first
    assert (
        first
        == file("approver", sheet, True, request, **terms)
        == file("approver", sheet, **terms)
    )
    assert first == file("approver", sheet, **{**terms, "filename": "renamed.pdf"}), (
        "A filename is not part of the fact"
    )
    refused(
        lambda: file("approver", sheet, **{**terms, "title": "Another title"}),
        "desk_document_filed",
    )
    query(f"""BEGIN;
INSERT INTO trading.publications SELECT '{catalog}',max(publication_order)+1,pg_current_xact_id() FROM trading.publications WHERE catalog_id='{catalog}';
INSERT INTO trading.counterparties SELECT catalog_id,id,2,code,name,(SELECT max(publication_order) FROM trading.publications WHERE catalog_id='{catalog}'),
 '2020-06-01T00:00:00Z' FROM trading.counterparties WHERE(catalog_id,id,revision)=('{catalog}','{party["counterpartyId"]}',1);
COMMIT;""")
    assert first == file("approver", sheet, **{**terms, "counterpartyRevision": 2}), (
        "A revised party is the same party"
    )
    assert (
        query(
            f"SELECT count(*) FROM desk.document_records WHERE catalog_id='{catalog}';"
        )
        == "1"
    )
    print(
        "PASS filing the same fact returns the first record; a changed title is refused and names it",
        flush=True,
    )

    # A second term-sheet reader shares the class; the trade reader has no document permission.
    refused(lambda: file("trader", pdf("trader"), **terms), "desk_denied")
    assert register("trader") == {"working": True, "classes": [], "rows": []}
    refused(
        lambda: call("document_details", "trader", "record", first["id"]), "desk_denied"
    )
    refused(lambda: content("trader", "record", first["id"]), "desk_denied")
    directory = json.loads(run(f"SELECT desk.directory('{catalog}');", "trader"))
    listed = directory["agreements"][0]
    assert (
        listed["has_file"] is True
        and "filename" not in listed
        and "sha256" not in listed
    ), listed
    listed = json.loads(run(f"SELECT desk.directory('{catalog}');", "editor"))[
        "agreements"
    ][0]
    assert listed["filename"] == "executed.pdf" and "sha256" not in listed, listed
    refused(lambda: content("approver", "agreement", master["id"]), "desk_denied")
    assert [c["class"] for c in register("approver")["classes"]] == ["term_sheet"]
    print(
        "PASS a reader without a class permission reads nothing, and the directory gives no filename or digest",
        flush=True,
    )

    # Links name exact rows, are matched by identity, and decide the parties.
    linked = fields(
        **{"class": "term_sheet"},
        title="Synthetic three-trade strip",
        documentDate="2020-11-25",
    )
    three = [fields(kind="agreement", id=master["id"])] + [
        fields(kind="trade", tradeId=t, revision=1) for t in trades
    ]
    strip = file("editor", pdf("strip"), links=three, **linked)
    for trade in trades:
        assert [row["id"] for row in register("editor", tradeId=trade)["rows"]] == [
            strip["id"]
        ]
    assert (
        len(
            [
                row
                for row in register("editor", agreementId=master["id"])["rows"]
                if row["id"] == strip["id"]
            ]
        )
        == 1
    )
    shown = next(row for row in register("editor")["rows"] if row["id"] == strip["id"])
    assert [link["kind"] for link in shown["links"]] == [
        "agreement",
        "trade",
        "trade",
        "trade",
    ] and shown["linksWithheld"] == 0
    assert (
        shown["counterparty"]["id"] == party["counterpartyId"]
        and shown["legalEntity"]["id"] == party["legalEntityId"]
    )
    refused(
        lambda: file(
            "editor",
            pdf("missing"),
            links=[fields(kind="trade", tradeId=str(uuid4()), revision=1)],
            **linked,
        ),
        "desk_document_links",
    )
    refused(
        lambda: file("editor", pdf("twice"), links=[three[1], three[1]], **linked),
        "desk_document_links",
    )
    refused(lambda: file("editor", pdf("no party"), **linked), "desk_document_party")
    other = {**party, "counterpartyId": "d5000000-0000-0000-0000-000000000002"}
    refused(
        lambda: file("editor", pdf("other party"), links=three[:1], **linked, **other),
        "desk_document_party",
    )
    supporting = fields(
        **{"class": "agreement_supporting"},
        title="Synthetic amendment letter",
        documentDate="2020-11-30",
    )
    refused(
        lambda: file("editor", pdf("unlinked"), **supporting, **party),
        "desk_document_links",
    )
    refused(
        lambda: file("editor", pdf("trade link"), links=three[1:2], **supporting),
        "desk_document_links",
    )
    letter = file("editor", pdf("letter"), links=three[:1], **supporting)
    assert letter["reference"] == "AS-000001"
    refused(
        lambda: file("approver", pdf("letter two"), links=three[:1], **supporting),
        "desk_denied",
    )
    print(
        "PASS links pin exact rows, decide the parties and are found by trade and agreement",
        flush=True,
    )

    # A confirmation file is filed against a recorded confirmation; identical bytes in another class disclose nothing.
    confirmation = call("record", "editor", uuid4(), fields(
        kind="confirmation", tradeId=trades[0], tradeRevision=1, effectiveAt="2020-12-02T00:00:00Z",
        reference="CP-2020-1", evidence="Synthetic matched confirmation", status="matched", expectedRevision=0,
    ))  # fmt: skip
    shared = pdf("shared bytes")
    paper = fields(
        **{"class": "trade_confirmation"},
        title="Countersigned confirmation",
        documentDate="2020-12-02",
    )
    confirmed = file(
        "editor",
        shared,
        links=[fields(kind="confirmation", id=confirmation["id"])],
        **paper,
    )
    assert confirmed["reference"] == "CF-000001"
    refused(
        lambda: file("editor", pdf("no confirmation"), links=three[1:2], **paper),
        "desk_document_links",
    )
    quiet = file("approver", shared, **{**terms, "title": "Second synthetic sheet"})
    assert quiet["reference"] == "TS-000003" and quiet["revision"] == 1, quiet
    assert (
        query(
            f"SELECT count(*) FROM desk.documents WHERE digest=sha256(decode('{shared.hex()}','hex'));"
        )
        == "1"
    )
    assert {row["class"] for row in register("approver")["rows"]} == {"term_sheet"}
    assert [
        row["id"]
        for row in register(
            "editor", tradeId=trades[0], classes=["trade_confirmation"]
        )["rows"]
    ] == [confirmed["id"]]
    print(
        "PASS a confirmation file links to its confirmation, and shared bytes stay within each class's readers",
        flush=True,
    )

    # Replace, correct, withdraw and reinstate are revisions; nothing is removed.
    better = pdf("term sheet one, rescanned")
    refused(
        lambda: change("approver", "replace", first["recordId"], 2, better),
        "desk_stale",
    )
    second = change("approver", "replace", first["recordId"], 1, better)
    assert second["revision"] == 2 and second["reference"] == first["reference"]
    assert (
        content("approver", "record", first["id"]) == sheet
        and content("approver", "record", second["id"]) == better
    )
    refused(lambda: file("approver", sheet, **terms), "desk_document_replaced")
    details = call("document_details", "approver", "record", second["id"])
    assert [r["revision"] for r in details["revisions"]] == [2, 1] and details[
        "byteSize"
    ] == len(better)
    assert (
        details["scan"]["state"] == "clean"
        and details["scan"]["engine"] == "synthetic-check"
    )
    corrected = change("approver", "correct", first["recordId"], 2, title="Synthetic winter strip, final", documentDate="2020-11-21",
                       links=[], **party)  # fmt: skip
    assert corrected["revision"] == 3
    assert corrected == change("approver", "correct", first["recordId"], 3, title="Synthetic winter strip, final",
                               documentDate="2020-11-21", links=[], **party), "A restated head is no new revision"  # fmt: skip
    refused(
        lambda: change("approver", "reinstate", first["recordId"], 3),
        "desk_document_status",
    )
    refused(
        lambda: change("approver", "withdraw", first["recordId"], 3, reason=" "),
        "desk_terms",
    )
    withdrawn = change(
        "approver",
        "withdraw",
        first["recordId"],
        3,
        reason="Filed against the wrong counterparty",
    )
    assert first["recordId"] not in {
        row["recordId"] for row in register("approver")["rows"]
    }
    hidden = next(
        row
        for row in register("approver", withdrawn=True)["rows"]
        if row["recordId"] == first["recordId"]
    )
    assert (
        hidden["status"] == "withdrawn"
        and hidden["reason"] == "Filed against the wrong counterparty"
    )
    refused(lambda: file("approver", better, **{**terms, "title": "Synthetic winter strip, final", "documentDate": "2020-11-21"}),
            "desk_document_withdrawn")  # fmt: skip
    assert content("approver", "record", withdrawn["id"]) == better, (
        "A withdrawn record keeps its content"
    )
    assert change("approver", "reinstate", first["recordId"], 4)["revision"] == 5
    # A correction that states no links keeps them; restated links replace them, and the earlier set is then free again.
    unstated = fields(
        links=None,
        legalEntityId=None,
        legalEntityRevision=None,
        counterpartyId=None,
        counterpartyRevision=None,
    )
    signed = change(
        "editor",
        "correct",
        strip["recordId"],
        1,
        title="Synthetic three-trade strip, signed",
        documentDate="2020-11-25",
        **unstated,
    )
    kept = next(row for row in register("editor")["rows"] if row["id"] == signed["id"])
    assert (
        signed["revision"] == 2
        and len(kept["links"]) == 4
        and kept["title"].endswith("signed")
    )
    refused(
        lambda: change(
            "editor",
            "correct",
            strip["recordId"],
            2,
            title="x",
            documentDate="2020-11-25",
            **{**unstated, **party},
        ),
        "desk_terms",
    )
    fewer = change("editor", "correct", strip["recordId"], 2, title="Synthetic three-trade strip, signed", documentDate="2020-11-25",
                   **{**unstated, "links": three[:3]})  # fmt: skip
    assert (
        fewer["revision"] == 3
        and len(
            next(row for row in register("editor")["rows"] if row["id"] == fewer["id"])[
                "links"
            ]
        )
        == 3
    )
    again = file("editor", pdf("strip"), links=three, **linked)
    assert again["recordId"] != strip["recordId"] and again["revision"] == 1, (
        "Links corrected away no longer claim the file"
    )
    refused(
        lambda: file(
            "editor",
            pdf("sheet with a confirmation"),
            links=[fields(kind="confirmation", id=confirmation["id"])],
            **linked,
        ),
        "desk_document_links",
    )
    for statement in ("UPDATE desk.document_records SET title='x'", "DELETE FROM desk.document_records", "DELETE FROM desk.document_downloads",
                      "DELETE FROM desk.scan_receipts"):  # fmt: skip
        refused(
            lambda statement=statement: query(
                statement + f" WHERE catalog_id='{catalog}';"
            ),
            "immutable",
        )
    print(
        "PASS replacing, correcting, withdrawing and reinstating write revisions and remove nothing",
        flush=True,
    )

    # Refused files.
    for body, filename in (
        (b"", "paper.pdf"),
        (b"PK\x03\x04" + b"0" * 64, "paper.pdf"),
        (pdf("docx"), "paper.docx"),
        (pdf("path"), "a/paper.pdf"),
    ):
        refused(lambda body=body, filename=filename: file("approver", body, len(body) >= 10, **{**terms, "title": "Refused", "filename": filename}),
                "desk_document")  # fmt: skip
    refused(lambda: call("record_scan", "approver", fields(digest="00", fileKind="pdf", byteSize=10, engine="e", engineVersion="1",
                                                         signatureVersion="1", verdict="clean", detection=None)), "desk_scan")  # fmt: skip
    print(
        "PASS an empty file, a file that is not a PDF and a filename that disagrees are refused",
        flush=True,
    )

    # A term sheet or a supporting document may be a packaged office file; signed papers stay PDF.
    # The database tests the container signature and the receipt's kind; the API validates the content.
    package = b"PK\x03\x04" + b"synthetic package " * 8
    office = {
        **terms,
        "title": "Synthetic strip, working copy",
        "filename": "strip.docx",
    }
    refused(
        lambda: file("approver", package, False, **office), "desk_document_unscanned"
    )
    as_pdf = clean_scan(catalog, package, "pdf")
    command = {
        "action": "file",
        "content": base64.b64encode(package).decode(),
        "links": [],
        **office,
    }
    refused(
        lambda: run(
            as_pdf
            + f"SELECT desk.file_document('{catalog}','{uuid4()}','{json.dumps(command)}'::jsonb);",
            "approver",
        ),
        "desk_document_unscanned",
    )
    working = file("approver", package, **office)
    assert content("approver", "record", working["id"]) == package
    sheet_file = change(
        "approver",
        "replace",
        working["recordId"],
        1,
        package + b"2",
        filename="strip.xlsx",
    )
    listed = call("document_details", "approver", "record", sheet_file["id"])
    assert [r["filename"] for r in listed["revisions"]] == ["strip.xlsx", "strip.docx"]
    workbook = file(
        "editor",
        package + b"3",
        links=three[:1],
        **{**supporting, "title": "Synthetic schedule", "filename": "schedule.xlsx"},
    )
    assert workbook["reference"].startswith("AS-")
    for refusal in (
        lambda: file(
            "editor",
            package + b"4",
            links=[fields(kind="confirmation", id=confirmation["id"])],
            **{**paper, "filename": "signed.docx"},
        ),
        lambda: file("approver", package + b"6", **{**office, "filename": "strip.pdf"}),
        lambda: file(
            "approver",
            pdf("named as a workbook"),
            **{**office, "filename": "strip.xlsx"},
        ),
        lambda: call(
            "record",
            "editor",
            uuid4(),
            {
                **agreement,
                "code": "office_master",
                "filename": "executed.docx",
                "pdf": base64.b64encode(package).decode(),
            },
            scanned=package,
        ),
    ):
        refused(refusal, "desk_document")
    # No receipt can name a macro-enabled kind, and a file so named is refused whatever receipt it carries.
    refused(
        lambda: file(
            "approver", package + b"5", **{**office, "filename": "strip.docm"}
        ),
        "desk_scan",
    )
    macro = {
        "action": "file",
        "content": base64.b64encode(package).decode(),
        "links": [],
        **office,
        "filename": "strip.docm",
    }
    refused(
        lambda: run(
            clean_scan(catalog, package, "docx")
            + f"SELECT desk.file_document('{catalog}','{uuid4()}','{json.dumps(macro)}'::jsonb);",
            "approver",
        ),
        "desk_document",
    )
    print(
        "PASS a term sheet or supporting document may be a packaged office file with a receipt of its kind; signed papers stay PDF",
        flush=True,
    )

    # Paging follows one order and neither repeats nor skips.
    everything = register("editor", withdrawn=True)["rows"]
    pages, cursor = [], None
    while True:
        page = register("editor", withdrawn=True, limit=2, after=cursor)
        pages.extend(page["rows"])
        cursor = page.get("next")
        if cursor is None:
            break
    assert [row["id"] for row in pages] == [row["id"] for row in everything] and len(
        {row["id"] for row in pages}
    ) == len(pages) > 4
    assert all("content" not in row and "sha256" not in row for row in everything)
    files = [row for row in everything if row["class"] == "agreement_file"]
    assert [
        (row["reference"], row["status"], row["documentDate"], row["filedAt"])
        for row in files
    ] == [("gas_master · revision 1", "executed", None, None)]
    assert [
        row["reference"] for row in register("editor", text="amendment")["rows"]
    ] == ["AS-000001"]
    assert [
        row["reference"]
        for row in register(
            "editor", documentFrom="2020-12-01", documentTo="2020-12-31"
        )["rows"]
    ] == ["CF-000001"]
    refused(lambda: register("editor", limit=0), "desk_terms")
    refused(lambda: register("editor", unknown=True), "desk_terms")
    print(
        "PASS the register pages in one order, lists an agreement's file once and never carries content",
        flush=True,
    )

    # Downloads are recorded; the full history is for the class's auditors.
    assert content("editor", "agreement", master["id"]) == agreement_file
    assert content("editor", "record", second["id"]) == better
    own = call("document_details", "approver", "record", second["id"])
    assert not own["downloadsComplete"] and len(own["downloads"]) == 3, own["downloads"]
    full = call("document_details", "editor", "record", second["id"])
    assert full["downloadsComplete"] and len(full["downloads"]) == 4, full["downloads"]
    assert (
        len(call("document_details", "editor", "agreement", master["id"])["downloads"])
        == 1
    )
    register("editor")
    assert (
        query(
            f"SELECT count(*) FROM desk.document_downloads WHERE catalog_id='{catalog}';"
        )
        == "6"
    ), "A list is not a download"
    print(
        "PASS each download is recorded once and a filer sees only their own",
        flush=True,
    )

    # Content stored before the gate has no receipt; a later detection warns and never locks the evidence.
    old = pdf("stored before the gate")
    query(f"""BEGIN;ALTER TABLE desk.documents DISABLE TRIGGER scanned_content;
INSERT INTO desk.documents VALUES('{catalog}',sha256(decode('{old.hex()}','hex')),decode('{old.hex()}','hex'));
ALTER TABLE desk.documents ENABLE TRIGGER scanned_content;COMMIT;""")

    def state(body: bytes) -> str:
        return json.loads(
            query(
                f"SELECT desk.scan_state('{catalog}',sha256(decode('{body.hex()}','hex')));"
            )
        )["state"]

    assert state(old) == "not_scanned" and state(better) == "clean"
    detection = fields(digest=hashlib.sha256(better).hexdigest(), fileKind="pdf", byteSize=len(better), engine="synthetic-check",
                     engineVersion="1", signatureVersion="2", verdict="detected", detection="Synthetic-Test-Signature")  # fmt: skip
    run(
        f"SELECT desk.record_scan('{catalog}','{json.dumps(detection)}'::jsonb);",
        "approver",
    )
    flagged = call("document_details", "approver", "record", second["id"])["scan"]
    assert (
        flagged["state"] == "detected"
        and flagged["signatureVersion"] == "2"
        and flagged["detection"] == "Synthetic-Test-Signature"
    )
    refused(
        lambda: content("approver", "record", second["id"]), "desk_document_detected"
    )
    assert content("approver", "record", second["id"], acknowledged=True) == better
    refused(
        lambda: run(
            f"SELECT desk.record_scan('{catalog}','{json.dumps(detection)}'::jsonb);",
            "trader",
        ),
        "desk_denied",
    )
    print(
        "PASS unscanned content is labelled, and a detected file is handed over only once acknowledged",
        flush=True,
    )


if __name__ == "__main__":
    main(checks)
