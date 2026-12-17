#!/usr/bin/env python3
"""Validate rendered Compose boundaries without starting containers or reading private settings."""
import argparse
import json
import os
from pathlib import Path
import subprocess


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--compose',type=Path,default=Path(__file__).resolve().parents[1]/'deploy/compose.yaml')
    args=parser.parse_args()
    environment={**os.environ,'STATE_ROOT':'/var/tmp/openetrm-synthetic-state','PRIVATE_ROOT':'/var/tmp/openetrm-synthetic-private','API_IMAGE':'openetrm-api:synthetic','GATEWAY_ADDRESS':'192.0.2.10','GATEWAY_PORT':'18080','DEPLOYMENT_PROJECT':'openetrm-synthetic','DATABASE_CONTAINER':'openetrm-synthetic-database','API_CONTAINER':'openetrm-synthetic-api'}
    rendered=json.loads(subprocess.check_output(['docker','compose','--env-file','/dev/null','-f',str(args.compose.resolve()),'--profile','collection','config','--format','json'],env=environment,text=True))
    services=rendered['services']
    for name in ['api','collector']:
        service=services[name]
        if service.get('tmpfs')!=['/tmp:size=64m,mode=1777'] or not service.get('read_only') or (name=='collector' and service.get('ports')):
            raise ValueError(f'{name} requires one bounded temporary mount, a read-only image, and collector ports must remain unpublished.')
        if set(service.get('cap_drop',[]))!={'ALL'}:raise ValueError('Application capabilities must be dropped.')
    if services['database'].get('ports') or not rendered['networks']['database'].get('internal'):
        raise ValueError('The database must remain on its private network without published ports.')
    ports=services['api'].get('ports',[])
    if len(ports)!=1 or ports[0].get('host_ip')!='192.0.2.10' or ports[0].get('target')!=8080 or str(ports[0].get('published'))!='18080':
        raise ValueError('Bind only the API listener to the explicitly supplied private gateway address.')
    if set(services['api']['networks'])!={'database','scanner','web_ingress'} or 'web_ingress' in services['collector']['networks']:
        raise ValueError('Only the API may join its gateway ingress bridge.')
    # The malware scanner's port is unauthenticated: only the API reaches it, and it reaches neither the database nor the gateway.
    scanner=services['scanner']
    if scanner.get('ports') or set(scanner['networks'])!={'scanner','scanner_updates'} or not rendered['networks']['scanner'].get('internal') \
            or any('scanner' in service['networks'] for name,service in services.items() if name not in('api','scanner')):
        raise ValueError('The scanner must stay unpublished on its own internal network with the API alone.')
    # The deployer refuses, and quarantines, a release whose API states no explicit limits for its candidate.
    from deploy_release import api_resources
    api_resources(rendered)
    from check_swarm_deployment import main as check_workers
    check_workers()
    print('PASS rendered deployment: valid private mounts, isolated database and collector, read-only API with explicit memory, processor and process limits, one explicit gateway binding, a scanner only the API reaches and no database/collector/scanner host ports')


if __name__=='__main__':main()
