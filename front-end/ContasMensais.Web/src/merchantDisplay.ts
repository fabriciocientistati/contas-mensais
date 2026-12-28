// Some statements append a location after a dot and end it with a country code.
const statementLocation = /\s+\.[\p{L}\d][\p{L}\d .'-]{2,32}\s+(?:BRA|BR)\s*$/iu

export function merchantDisplay(description: string) {
  const location = description.match(statementLocation)
  if (location?.index === undefined || location.index < 2) return description

  const merchant = description
    .slice(0, location.index)
    .trim()
    .replace(/([\p{Ll}])([\p{Lu}](?=\p{Ll}))/gu, '$1 $2')
    .replace(/(\p{Lu})(\p{Lu}\p{Ll})/gu, '$1 $2')
    .replace(/\bcomercioe?\b/gi, 'Comércio')
    .replace(/\s{2,}/g, ' ')

  return merchant || description
}
