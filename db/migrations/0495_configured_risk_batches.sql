-- One original command for a configured multipart admission. Recovery never
-- recompiles expired read proofs or resolves newer settings.
BEGIN;
SELECT 1 FROM security.epoch FOR UPDATE;
CREATE FUNCTION risk.batch_identity() RETURNS TABLE(tenant_id uuid,workspace_id uuid,principal_id uuid)
LANGUAGE sql VOLATILE SECURITY DEFINER SET search_path=pg_catalog AS $$
 SELECT c.tenant_id,c.workspace_id,c.actor_id FROM security.request_contexts c
 WHERE c.backend_pid=pg_backend_pid() AND c.transaction_id=pg_current_xact_id_if_assigned()
 AND c.runtime_login=session_user AND security.has_permission('RunScenario');
$$;
ALTER FUNCTION risk.batch_identity() OWNER TO openetrm_security_owner;
REVOKE ALL ON FUNCTION risk.batch_identity() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION risk.batch_identity() TO openetrm_runtime;
CREATE TABLE risk.configured_batches(
 id uuid PRIMARY KEY,tenant_id uuid NOT NULL,workspace_id uuid NOT NULL,principal_id uuid NOT NULL,
 catalog_id uuid NOT NULL,request_id uuid NOT NULL,request jsonb NOT NULL,admission text NOT NULL,
 parts integer NOT NULL CHECK(parts BETWEEN 1 AND 256),
 UNIQUE(tenant_id,workspace_id,principal_id,catalog_id,request_id),
 FOREIGN KEY(tenant_id,workspace_id,principal_id) REFERENCES security.workspace_memberships(tenant_id,workspace_id,principal_id)
);
CREATE TABLE risk.configured_batch_jobs(
 batch_id uuid NOT NULL REFERENCES risk.configured_batches(id),part integer NOT NULL CHECK(part BETWEEN 1 AND 256),
 catalog_id uuid NOT NULL,job_id uuid NOT NULL,command jsonb NOT NULL,
 PRIMARY KEY(batch_id,part),UNIQUE(job_id),FOREIGN KEY(catalog_id,job_id) REFERENCES risk.jobs(catalog_id,id)
);
ALTER TABLE risk.configured_batches ENABLE ROW LEVEL SECURITY;
ALTER TABLE risk.configured_batches FORCE ROW LEVEL SECURITY;
ALTER TABLE risk.configured_batch_jobs ENABLE ROW LEVEL SECURITY;
ALTER TABLE risk.configured_batch_jobs FORCE ROW LEVEL SECURITY;
CREATE POLICY own_batch ON risk.configured_batches TO openetrm_runtime
 USING(EXISTS(SELECT 1 FROM risk.batch_identity() i WHERE(i.tenant_id,i.workspace_id,i.principal_id)=(configured_batches.tenant_id,configured_batches.workspace_id,configured_batches.principal_id)))
 WITH CHECK(EXISTS(SELECT 1 FROM risk.batch_identity() i WHERE(i.tenant_id,i.workspace_id,i.principal_id)=(configured_batches.tenant_id,configured_batches.workspace_id,configured_batches.principal_id)));
CREATE POLICY own_batch_jobs ON risk.configured_batch_jobs TO openetrm_runtime
 USING(EXISTS(SELECT 1 FROM risk.configured_batches b WHERE b.id=batch_id))
 WITH CHECK(EXISTS(SELECT 1 FROM risk.configured_batches b WHERE b.id=batch_id AND b.catalog_id=configured_batch_jobs.catalog_id));
GRANT SELECT,INSERT ON risk.configured_batches,risk.configured_batch_jobs TO openetrm_runtime;
CREATE TRIGGER immutable_batch BEFORE UPDATE OR DELETE ON risk.configured_batches
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
CREATE TRIGGER immutable_batch_job BEFORE UPDATE OR DELETE ON risk.configured_batch_jobs
 FOR EACH ROW EXECUTE FUNCTION market_data.guard_knowledge_receipt();
COMMIT;
