using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;

namespace FrenRider.Services;

internal static class AutomaticHardTargetChooser
{
    internal static unsafe IBattleNpc? Choose(
        IPlayerCharacter player, ushort joinedFateId, bool fateOnly, bool excludeFateEnemies,
        float maxDistance, bool requireLineOfSight)
    {
        if (player is { IsDead: true } or { CurrentHp: 0 } or { GameObjectId: 0 or 0xE0000000 }
            || !float.IsFinite(maxDistance) || maxDistance <= 0 || fateOnly && (joinedFateId == 0 || excludeFateEnemies))
            return null;

        var origin = player.Position;
        SceneManager* collision = null;
        if (requireLineOfSight)
        {
            collision = LoadedCollisionScene();
            if (collision == null)
                return null;
        }

        IBattleNpc? best = null;
        (bool Engaged, float Distance, ulong Id) bestRank = default;
        HashSet<ulong>? partyIds = null;
        foreach (var obj in Plugin.ObjectTable)
        {
            if (obj is not IBattleNpc
                {
                    BattleNpcKind: BattleNpcSubKind.Combatant,
                    Address: not 0,
                    GameObjectId: not (0 or 0xE0000000),
                    EntityId: not (0 or 0xE0000000),
                    IsTargetable: true,
                    IsDead: false,
                    MaxHp: > 0,
                    CurrentHp: > 0,
                } target)
                continue;

            var native = (Character*)target.Address;
            if (!native->CharacterData.IsHostile)
                continue;

            var position = target.Position;
            var distance = Vector3.Distance(origin, position);
            if (!AllowsCandidate(native->GameObject.FateId, joinedFateId, fateOnly, excludeFateEnemies, distance, maxDistance))
                continue;

            var engaged = false;
            if (native->CharacterData.InCombat)
            {
                ulong enemyTarget = native->TargetId;
                if (enemyTarget is not (0 or 0xE0000000))
                    engaged = enemyTarget == player.GameObjectId || (partyIds ??= ReadPartyIds()).Contains(enemyTarget);
            }

            var rank = (engaged, distance, target.GameObjectId);
            if (best != null && !IsPreferred(rank, bestRank))
                continue;
            if (collision != null && !HasClearRay(origin, position, collision->StreamingSphere))
                continue;

            best = target;
            bestRank = rank;
        }

        return best;
    }

    internal static bool AllowsCandidate(ushort fateId, ushort joinedFateId, bool fateOnly, bool excludeFateEnemies,
        float distance, float maxDistance)
    {
        if (!float.IsFinite(distance) || distance < 0 || !float.IsFinite(maxDistance) || maxDistance <= 0 || distance > maxDistance)
            return false;
        if (excludeFateEnemies && fateId != 0)
            return false;
        return !fateOnly || joinedFateId != 0 && fateId == joinedFateId;
    }

    internal static bool IsPreferred((bool Engaged, float Distance, ulong Id) candidate, (bool Engaged, float Distance, ulong Id) current)
    {
        if (candidate.Engaged != current.Engaged)
            return candidate.Engaged;
        return candidate.Distance < current.Distance || candidate.Distance == current.Distance && candidate.Id < current.Id;
    }

    private static HashSet<ulong> ReadPartyIds()
    {
        var ids = new HashSet<ulong>();
        foreach (var member in Plugin.PartyList)
        {
            if (member.GameObject is IPlayerCharacter { GameObjectId: not (0 or 0xE0000000) } actor)
                ids.Add(actor.GameObjectId);
        }
        return ids;
    }

    // The raycast reports false for an unavailable module as well as a clear path.
    private static unsafe SceneManager* LoadedCollisionScene()
    {
        var framework = Framework.Instance();
        if (framework == null || BGCollisionModule.Addresses.RaycastMaterialFilter.Value == 0)
            return null;
        var module = framework->BGCollisionModule;
        if (module == null || module->ShuttingDown || module->LoadInProgressCounter != 0)
            return null;
        var manager = module->SceneManager;
        if (manager == null || manager->FirstScene == null)
            return null;
        var scene = manager->FirstScene->Scene;
        return scene != null && scene->NumLoading == 0 && scene->NumColliders > 0 ? manager : null;
    }

    private static bool HasClearRay(Vector3 origin, Vector3 target, Vector4 streamingSphere)
    {
        var eyeOffset = new Vector3(0f, 2f, 0f);
        var start = origin + eyeOffset;
        var end = target + eyeOffset;
        var delta = end - start;
        var length = delta.Length();
        return float.IsFinite(length) && length > 0f && InsideStreamingSphere(start, streamingSphere)
            && InsideStreamingSphere(end, streamingSphere)
            && !BGCollisionModule.RaycastMaterialFilter(start, delta / length, out _, length);
    }

    private static bool InsideStreamingSphere(Vector3 position, Vector4 sphere)
        => float.IsFinite(sphere.W) && sphere.W > 0f
            && Vector3.Distance(position, new Vector3(sphere.X, sphere.Y, sphere.Z)) <= sphere.W;
}
