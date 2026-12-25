import {
  House,
  Utensils,
  CarFront,
  HeartPulse,
  GraduationCap,
  Clapperboard,
  BriefcaseBusiness,
  Tag,
  CreditCard,
  ArrowDownLeft,
} from 'lucide-react'
import type { Category } from '../finance'
const icons: Record<string, typeof Tag> = {
  Moradia: House,
  Alimentação: Utensils,
  Transporte: CarFront,
  Saúde: HeartPulse,
  Educação: GraduationCap,
  Lazer: Clapperboard,
  Salário: BriefcaseBusiness,
}
export function CategoryIcon({
  category,
  card,
  income,
}: {
  category?: Category
  card?: boolean
  income?: boolean
}) {
  const Icon = card ? CreditCard : (icons[category?.name ?? ''] ?? (income ? ArrowDownLeft : Tag))
  const color = category?.color ?? (income ? '#0e9872' : '#7b8190')
  return (
    <span className="category-icon" style={{ backgroundColor: color + '1a' }}>
      <Icon style={{ color }} />
    </span>
  )
}
