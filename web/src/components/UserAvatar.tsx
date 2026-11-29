import React from 'react';

export interface AvatarOption {
  id: string;
  label: string;
  emoji: string;
}

export const AVATAR_OPTIONS: AvatarOption[] = [
  { id: '', label: 'Initial', emoji: '' },
  { id: 'fox', label: 'Kitsune', emoji: '🦊' },
  { id: 'nin', label: 'Shinobi', emoji: '🥷' },
  { id: 'cat', label: 'Cat', emoji: '🐱' },
  { id: 'drg', label: 'Dragon', emoji: '🐉' },
  { id: 'bot', label: 'Mecha', emoji: '🤖' },
  { id: 'aln', label: 'Arcade', emoji: '👾' },
  { id: 'ghs', label: 'Ghost', emoji: '👻' },
  { id: 'ast', label: 'Space', emoji: '🧑‍🚀' },
  { id: 'owl', label: 'Owl', emoji: '🦉' },
  { id: 'crn', label: 'Royal', emoji: '👑' },
  { id: 'pop', label: 'Cinema', emoji: '🍿' }
];

export function parseAvatarSpec(raw?: string): { color: string; iconId: string } {
  if (!raw) return { color: '#6366f1', iconId: '' };
  const [color, iconId = ''] = raw.split('|');
  return { color: color || '#6366f1', iconId };
}

export function formatAvatarSpec(color: string, iconId: string): string {
  return iconId ? `${color}|${iconId}` : color;
}

interface UserAvatarProps {
  displayName?: string;
  avatarColor?: string;
  sizeClass?: string;
  textClass?: string;
}

export const UserAvatar: React.FC<UserAvatarProps> = ({
  displayName = '?',
  avatarColor,
  sizeClass = 'h-8 w-8',
  textClass = 'text-xs'
}) => {
  const { color, iconId } = parseAvatarSpec(avatarColor);
  const opt = AVATAR_OPTIONS.find((a) => a.id === iconId);
  const content = opt?.emoji || displayName.slice(0, 1).toUpperCase();

  return (
    <div
      className={`${sizeClass} rounded-full flex items-center justify-center font-bold text-white shrink-0 select-none ${textClass}`}
      style={{ backgroundColor: color }}
    >
      {content}
    </div>
  );
};
