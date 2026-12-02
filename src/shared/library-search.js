import {nameKey} from './name-key.js';

// Match the native library's compatibility normalization, Unicode case folding
// and whitespace rules, including NEL and BOM pasted from other applications.
export const searchText=value=>nameKey(String(value??'').normalize('NFKC'));
export const searchTerms=query=>searchText(query).split(/[\s\u0085]+/u).filter(Boolean);
