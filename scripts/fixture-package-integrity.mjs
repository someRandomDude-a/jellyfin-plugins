import {createReadStream} from 'node:fs';
import {createHash} from 'node:crypto';

// Verify the native catalog checksum before installing owned local test packages.
// This detects changed/corrupt bytes; a catalog checksum is not a source signature.
export async function verifyFixturePackage(file,checksum){
    if(typeof checksum!=='string'||!/^[a-f0-9]{32}$/i.test(checksum))throw Error('Fixture package catalog checksum is missing or invalid');
    const hash=createHash('md5');let bytes=0;
    for await(const chunk of createReadStream(file)){
        bytes+=chunk.length;
        if(bytes>256*1024*1024)throw Error('Fixture package exceeds the bounded archive size');
        hash.update(chunk);
    }
    if(!bytes||hash.digest('hex')!==checksum.toLowerCase())throw Error('Fixture package checksum mismatch; refusing installation');
}
