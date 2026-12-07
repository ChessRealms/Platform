import { execFileSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, readFileSync, rmSync, rmdirSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { resolve } from 'node:path';
import { create, fromBinary, toBinary } from '@bufbuild/protobuf';
import {
  CodeGeneratorRequestSchema, CodeGeneratorResponseSchema, FileDescriptorSetSchema,
} from '@bufbuild/protobuf/wkt';

const appDir = resolve(import.meta.dirname, '..');
const schemaDir = resolve(appDir, '../../docs/proposals');
const schemaName = 'live_game_board_v1.proto';
const protoc = process.argv[2] ?? 'protoc';
const temporaryDir = mkdtempSync(resolve(tmpdir(), 'chessrealms-board-'));
const descriptorPath = resolve(temporaryDir, 'board.pb');
let descriptor;
try {
  execFileSync(protoc, [
    '--descriptor_set_out=' + descriptorPath, '--include_source_info', schemaName,
  ], { cwd: schemaDir });
  descriptor = fromBinary(FileDescriptorSetSchema, readFileSync(descriptorPath));
} finally {
  rmSync(descriptorPath, { force: true });
  rmdirSync(temporaryDir);
}

const request = create(CodeGeneratorRequestSchema, {
  fileToGenerate: [schemaName],
  protoFile: descriptor.file,
  parameter: 'target=ts',
});
const response = fromBinary(CodeGeneratorResponseSchema, execFileSync(process.execPath, [
  resolve(appDir, 'node_modules/@bufbuild/protoc-gen-es/bin/protoc-gen-es'),
], { input: toBinary(CodeGeneratorRequestSchema, request) }));

const [file] = response.file;
const outputName = 'live_game_board_v1_pb.ts';
if (response.error || response.file.length !== 1 || file?.name !== outputName || !file.content) {
  throw new Error(response.error || 'Unexpected live board schema generator output.');
}
const outputDir = resolve(appDir, 'src/app/games/protobuf');
mkdirSync(outputDir, { recursive: true });
writeFileSync(resolve(outputDir, outputName), file.content.trimEnd() + '\n');
