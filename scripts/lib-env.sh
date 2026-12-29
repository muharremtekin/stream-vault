# Shared helpers for the StreamVault scripts. Source this file; do not run it.

# load_env_file <path>
# Exports the KEY=value lines of an env file, reading it the way docker compose
# does: a variable already set in the shell wins, surrounding quotes and inline
# comments are removed. ${VAR} references are not expanded. A missing file is
# not an error.
load_env_file() {
  local file=$1 line key value seen=" "
  local double_quoted='^"([^"]*)"' single_quoted="^'([^']*)'"

  [[ -f $file ]] || return 0

  while IFS= read -r line || [[ -n $line ]]; do
    line=${line#$'\xef\xbb\xbf'}
    line=${line%$'\r'}
    [[ $line =~ ^[A-Z_][A-Z0-9_]*= ]] || continue
    key=${line%%=*}
    value=${line#*=}

    # A later line in the file overrides an earlier one, but not the shell.
    if [[ $seen != *" $key "* && -n ${!key+x} ]]; then
      continue
    fi

    if [[ $value =~ ^[[:space:]]+# ]]; then
      value=
    else
      value=${value#"${value%%[![:space:]]*}"}
      if [[ $value =~ $double_quoted || $value =~ $single_quoted ]]; then
        value=${BASH_REMATCH[1]}
      else
        value=${value%%[[:space:]]#*}
        value=${value%"${value##*[![:space:]]}"}
      fi
    fi

    export "$key=$value"
    seen+="$key "
  done < "$file"
}

# url_encode <string>
# Percent-encodes a value for use as the user or password part of a URL.
url_encode() {
  local LC_ALL=C
  local input=$1 output= char byte i

  for ((i = 0; i < ${#input}; i++)); do
    char=${input:i:1}
    case $char in
      [a-zA-Z0-9._~-]) output+=$char ;;
      *)
        printf -v byte '%d' "'$char"
        printf -v char '%%%02X' "$((byte & 255))"
        output+=$char
        ;;
    esac
  done

  printf '%s' "$output"
}
