'use strict';

const path = require('path');
const fs = require('fs');
const json5 = require('json5');

/**
 * @typedef {import('esbuild').Plugin} Plugin
 */

/**
 * @typedef {Object} GqlRedirectPluginOptions
 * @property {boolean} [verbose=false] Whether to enable verbose logging
 * @property {string} [tsconfigPath='./tsconfig.json'] Path to tsconfig.json file for path alias resolution
 */

/**
 * @typedef {{ alias: string, paths: string[] }} PathMapping
 */

/**
 * Loads and parses TypeScript configuration for path alias resolution
 * @param {string} tsconfigPath
 * @returns {PathMapping[]}
 */
function loadTsconfigPaths(tsconfigPath) {
  try {
    const tsconfig = json5.parse(fs.readFileSync(tsconfigPath, 'utf8'));
    const baseUrl = (tsconfig.compilerOptions && tsconfig.compilerOptions.baseUrl) || './';
    const paths = (tsconfig.compilerOptions && tsconfig.compilerOptions.paths) || {};

    return Object.entries(paths).map(([alias, pathList]) => ({
      alias: alias.replace(/\/\*$/, ''),
      paths: /** @type {string[]} */ (pathList).map(p =>
        path.resolve(path.dirname(tsconfigPath), baseUrl, p.replace(/\/\*$/, ''))
      ),
    }));
  } catch (error) {
    console.warn(`[gql-redirect] Failed to load tsconfig from ${tsconfigPath}:`, error);
    return [];
  }
}

/**
 * Resolves a module path that might use TypeScript path aliases
 * @param {string} modulePath
 * @param {PathMapping[]} pathMappings
 * @param {string} resolveDir
 * @returns {string[]}
 */
function resolvePathAlias(modulePath, pathMappings, resolveDir) {
  const possiblePaths = [];

  for (const mapping of pathMappings) {
    if (modulePath === mapping.alias || modulePath.startsWith(mapping.alias + '/')) {
      const remainingPath = modulePath.slice(mapping.alias.length);
      const cleanRemainingPath = remainingPath.startsWith('/') ? remainingPath.slice(1) : remainingPath;

      for (const basePath of mapping.paths) {
        const resolvedPath = cleanRemainingPath ? path.join(basePath, cleanRemainingPath) : basePath;
        possiblePaths.push(resolvedPath);
      }
    }
  }

  if (possiblePaths.length === 0) {
    possiblePaths.push(path.resolve(resolveDir, modulePath));
  }

  return possiblePaths;
}

/**
 * @param {GqlRedirectPluginOptions} [options]
 * @returns {Plugin}
 */
function gqlRedirectPlugin({ verbose = false, tsconfigPath = './tsconfig.json' } = {}) {
  return {
    name: 'gql-redirect',
    setup(build) {
      const mappings = loadTsconfigPaths(tsconfigPath);
      build.onResolve({ filter: /\.gql$/ }, args => {
        const paths = resolvePathAlias(args.path, mappings, args.resolveDir);
        for (const file of paths) {
          const generated = file + '.ts';
          if (fs.existsSync(generated)) {
            if (verbose) console.log(`[gql-redirect] ${args.path} -> ${generated}`);
            return { path: generated };
          }
        }
        console.warn(`[gql-redirect] Missing ${args.path}.ts. Run pnpm exec geex check --write.`);
        return null;
      });
    },
  };
}

module.exports = gqlRedirectPlugin;
module.exports.default = gqlRedirectPlugin;
module.exports.gqlRedirectPlugin = gqlRedirectPlugin;
