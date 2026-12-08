import type { Parcel, ParcelType } from '../api/views';

/** One stage of a type and the parcels of that type at that stage, in the order the parcel list answers them. */
export type StageColumn = { readonly stage: string; readonly parcels: readonly Parcel[] };

/** One type the type list answers, with one column per stage it lists, in the order it lists them. */
export type TypeColumns = { readonly type: ParcelType; readonly columns: readonly StageColumn[] };

/**
 * A project's parcels laid out by their type's stages, with every parcel that fits no column set apart: one whose type
 * name matches no type the list answers, or whose stage is not exactly one of the stages its type lists.
 */
export type Board = { readonly types: readonly TypeColumns[]; readonly apart: readonly Parcel[] };

/**
 * Whether a parcel's type name names a type, ignoring case as the daemon matches definition names
 * (DefinitionResolution.SameName, an ordinal comparison ignoring case).
 */
export function sameName(one: string, other: string): boolean {
  return one.length === other.length && one.toUpperCase() === other.toUpperCase();
}

/**
 * Lays the parcels out by the types given. A parcel matches the first type whose name it names ignoring case, and sits
 * in the first column whose stage equals its own exactly, as ParcelType.IsStage compares stages. Neither the type hash
 * the parcel keeps nor the one the type list answers plays any part.
 */
export function layOut(types: readonly ParcelType[], parcels: readonly Parcel[]): Board {
  const placed = types.map((type) => ({ type, columns: type.stages.map((stage) => ({ stage, parcels: [] as Parcel[] })) }));
  const apart: Parcel[] = [];
  for (const parcel of parcels) {
    const column = placed
      .find((candidate) => sameName(candidate.type.name, parcel.type))
      ?.columns.find((candidate) => candidate.stage === parcel.stage);
    if (column === undefined) {
      apart.push(parcel);
    } else {
      column.parcels.push(parcel);
    }
  }

  return { types: placed, apart };
}
